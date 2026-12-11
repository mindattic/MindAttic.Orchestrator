//! The page's terminal streams to UiHost's `/term`, relayed by the shell (M.ORCH-T4170): the Rust counterpart of the
//! Electron kit's `streamRelay`, until the Tauri kit ships its own (M.COMP-T502). The page opens a stream with a
//! Tauri command; Rust opens the loopback WebSocket and sends the first frame with the token itself (the mirror of
//! `termFirstFrame` in the Electron app's `shared/termWire.ts`), then relays the socket's messages both ways
//! unchanged (protocol.md section 6). Output reaches the page as raw bytes, the messages already waiting joined
//! into one. The page never gets the token, the port or the socket's URL.
//! The same relay carries the `peer-chat` stream to `/peer-chat` (M.ORCH-T4789): text frames both ways, untouched.

use std::collections::HashMap;
use std::sync::atomic::{AtomicU32, Ordering};
use std::sync::{Arc, Mutex};
use std::time::Duration;

use futures_util::{FutureExt, SinkExt, StreamExt};
use serde_json::{json, Value};
use tauri::ipc::{Channel, InvokeBody, InvokeResponseBody, Request};
use tauri::State;
use tokio::sync::{mpsc, watch};
use tokio_tungstenite::tungstenite::Message;

use mindattic_tauri_main::Backends;

/// termWire.ts's `TERM_STREAM` and `TERM_PATH`.
const TERM_STREAM: &str = "term";
const TERM_PATH: &str = "/term";
/// termWire.ts's `TERM_MAX_MESSAGE_BYTES`: a larger message from the page closes the stream with 1009.
const MAX_MESSAGE_BYTES: usize = 64 * 1024;
/// peerChatWire.ts's `PEER_CHAT_STREAM` and `PEER_CHAT_PATH` (M.ORCH-T4789): the chat's JSON-RPC text frames, relayed untouched.
const PEER_CHAT_STREAM: &str = "peer-chat";
const PEER_CHAT_PATH: &str = "/peer-chat";
/// The largest frame the page may send a peer chat, as the WebShell's relay (`BridgeRelay.MaxFrameBytes`).
const PEER_CHAT_MAX_MESSAGE_BYTES: usize = 4 * 1024 * 1024;
/// peerChatWire.ts's `MAX_NAME`.
const MAX_NAME: usize = 128;
const MAX_SESSION_ID: usize = 200;
const MAX_SIZE: f64 = 4096.0;

// No setting holds these; they are this relay's limits, in one place.
const CONNECT_TIMEOUT: Duration = Duration::from_secs(5);
/// Output messages already waiting on the socket are joined into one for the page, up to this many bytes.
const BATCH_BYTES: usize = 256 * 1024;
/// Bytes handed to the page that it has not acknowledged; past it the relay stops reading the socket, so a page
/// that stopped reading backs up into UiHost.
const UNREAD_BYTES: u64 = 4 * 1024 * 1024;
/// The header of `term_input` that carries the stream's id; its body is the input's bytes.
const ID_HEADER: &str = "term-id";

const CLOSE_NORMAL: u16 = 1000;
const CLOSE_NO_STATUS: u16 = 1005;
const CLOSE_ABNORMAL: u16 = 1006;
const CLOSE_TOO_BIG: u16 = 1009;
const NOT_RUNNING: &str = "UiHost is not running yet.";
const NOT_OPENED: &str = "The terminal stream could not be opened.";
const UNKNOWN_STREAM: &str = "No stream has that name.";
const BAD_PARAMS: &str = "A terminal stream needs a sessionId, cols and rows.";
const BAD_PEER_CHAT_PARAMS: &str = "A peer chat stream needs a machine and a chatId.";

enum Out {
    Text(String),
    Binary(Vec<u8>),
    Close,
}

struct Open {
    label: String,
    out: mpsc::UnboundedSender<Out>,
    acked: watch::Sender<u64>,
}

/// Every webview's open terminal streams, by id.
#[derive(Default)]
pub struct Terms {
    next: AtomicU32,
    open: Mutex<HashMap<u32, Open>>,
}

impl Terms {
    /// Ends a webview's streams, when its window is gone or its page loads again.
    pub fn drop_for(&self, label: &str) {
        if let Ok(mut open) = self.open.lock() {
            open.retain(|_, stream| stream.label != label);
        }
    }

    /// Queues a message for the socket in the order the page sent it.
    fn queue(&self, label: &str, id: u32, message: Out) {
        if let Ok(open) = self.open.lock() {
            if let Some(stream) = open.get(&id).filter(|stream| stream.label == label) {
                let _ = stream.out.send(message);
            }
        }
    }

    fn remove(&self, id: u32) {
        if let Ok(mut open) = self.open.lock() {
            open.remove(&id);
        }
    }
}

/// termWire.ts's `isSize`: a whole number from 1 to 4096.
fn size(value: Option<&Value>) -> Option<u64> {
    let number = value?.as_f64()?;
    (number.fract() == 0.0 && number > 0.0 && number <= MAX_SIZE).then_some(number as u64)
}

/// `/term`'s first frame, `{ token, sessionId, cols, rows }`; refuses what termWire.ts's `readTermParams` refuses.
fn first_frame(token: &str, params: &Value) -> Result<String, &'static str> {
    let params = params.as_object().ok_or(BAD_PARAMS)?;
    let session_id = params.get("sessionId").and_then(Value::as_str).ok_or(BAD_PARAMS)?;
    // A JavaScript string's length is its UTF-16 units.
    if session_id.is_empty() || session_id.encode_utf16().count() > MAX_SESSION_ID {
        return Err(BAD_PARAMS);
    }
    let cols = size(params.get("cols")).ok_or(BAD_PARAMS)?;
    let rows = size(params.get("rows")).ok_or(BAD_PARAMS)?;
    Ok(json!({ "token": token, "sessionId": session_id, "cols": cols, "rows": rows }).to_string())
}

/// A machine name or chat id: a non-empty string of at most `MAX_NAME` UTF-16 units.
fn name(params: &serde_json::Map<String, Value>, key: &str) -> Option<String> {
    let text = params.get(key)?.as_str()?;
    (!text.is_empty() && text.encode_utf16().count() <= MAX_NAME).then(|| text.to_string())
}

/// `/peer-chat`'s first frame, `{ token, machine, chatId }`; refuses what peerChatWire.ts's `readPeerChatParams` refuses.
fn peer_chat_first_frame(token: &str, params: &Value) -> Result<String, &'static str> {
    let params = params.as_object().ok_or(BAD_PEER_CHAT_PARAMS)?;
    let machine = name(params, "machine").ok_or(BAD_PEER_CHAT_PARAMS)?;
    let chat_id = name(params, "chatId").ok_or(BAD_PEER_CHAT_PARAMS)?;
    Ok(json!({ "token": token, "machine": machine, "chatId": chat_id }).to_string())
}

fn event(value: Value) -> InvokeResponseBody {
    InvokeResponseBody::Json(value.to_string())
}

/// Opens the stream `name` for this webview and answers its id. Output arrives on `on_event` as raw bytes, the
/// host's text messages as `{ text }` and the end of the stream as `{ closed: [code, reason] }`.
#[tauri::command]
pub async fn term_open(
    webview: tauri::Webview,
    backends: State<'_, Backends>,
    terms: State<'_, Arc<Terms>>,
    name: String,
    params: Value,
    on_event: Channel<InvokeResponseBody>,
) -> Result<u32, String> {
    let (path, max_message_bytes, first_frame): (&str, usize, fn(&str, &Value) -> Result<String, &'static str>) = match name.as_str() {
        TERM_STREAM => (TERM_PATH, MAX_MESSAGE_BYTES, first_frame),
        PEER_CHAT_STREAM => (PEER_CHAT_PATH, PEER_CHAT_MAX_MESSAGE_BYTES, peer_chat_first_frame),
        _ => return Err(UNKNOWN_STREAM.into()),
    };
    let live = backends.refresh_default().await.ok_or(NOT_RUNNING)?;
    let hello = first_frame(&live.token, &params)?;
    // The error is not passed on: the page learns nothing about the socket.
    let (mut socket, _) = tokio::time::timeout(CONNECT_TIMEOUT, tokio_tungstenite::connect_async(format!("ws://127.0.0.1:{}{path}", live.port)))
        .await
        .map_err(|_| NOT_OPENED)?
        .map_err(|_| NOT_OPENED)?;
    socket.send(Message::text(hello)).await.map_err(|_| NOT_OPENED)?;
    let id = terms.next.fetch_add(1, Ordering::Relaxed) + 1;
    let (out, mut outbound) = mpsc::unbounded_channel::<Out>();
    let (acked, mut acks) = watch::channel(0u64);
    terms.open.lock().map_err(|_| NOT_OPENED)?.insert(id, Open { label: webview.label().to_string(), out, acked });
    let terms = Arc::clone(&terms);
    tauri::async_runtime::spawn(async move {
        let (mut sink, mut stream) = socket.split();
        let mut delivered = 0u64;
        // A message read while joining output that was not output: it is handled next, in its place.
        let mut held = None;
        let (code, reason) = loop {
            let message = match held.take() {
                Some(message) => message,
                None => {
                    let reading = delivered.saturating_sub(*acks.borrow()) < UNREAD_BYTES;
                    tokio::select! {
                        message = outbound.recv() => {
                            let sent = match message {
                                Some(Out::Text(text)) if text.len() > max_message_bytes => break (CLOSE_TOO_BIG, "message too big".to_string()),
                                Some(Out::Binary(bytes)) if bytes.len() > max_message_bytes => break (CLOSE_TOO_BIG, "message too big".to_string()),
                                Some(Out::Text(text)) => sink.send(Message::text(text)).await,
                                Some(Out::Binary(bytes)) => sink.send(Message::binary(bytes)).await,
                                Some(Out::Close) => break (CLOSE_NORMAL, String::new()),
                                // The window is gone or its page loaded again: nobody is left to tell.
                                None => {
                                    let _ = sink.close().await;
                                    return;
                                }
                            };
                            if sent.is_err() {
                                break (CLOSE_ABNORMAL, "connection lost".to_string());
                            }
                            continue;
                        }
                        message = stream.next(), if reading => message,
                        changed = acks.changed(), if !reading => {
                            if changed.is_err() {
                                let _ = sink.close().await;
                                return;
                            }
                            continue;
                        }
                    }
                }
            };
            let body = match message {
                Some(Ok(Message::Binary(bytes))) => {
                    let mut batch = Vec::from(bytes);
                    while batch.len() < BATCH_BYTES {
                        match stream.next().now_or_never() {
                            Some(Some(Ok(Message::Binary(more)))) => batch.extend_from_slice(&more),
                            Some(other) => {
                                held = Some(other);
                                break;
                            }
                            None => break,
                        }
                    }
                    delivered += batch.len() as u64;
                    InvokeResponseBody::Raw(batch)
                }
                Some(Ok(Message::Text(text))) => {
                    delivered += text.len() as u64;
                    event(json!({ "text": text.as_str() }))
                }
                Some(Ok(Message::Close(frame))) => break frame.map_or((CLOSE_NO_STATUS, String::new()), |frame| (frame.code.into(), frame.reason.to_string())),
                Some(Ok(_)) => continue,
                Some(Err(_)) | None => break (CLOSE_ABNORMAL, "connection lost".to_string()),
            };
            if on_event.send(body).is_err() {
                break (CLOSE_ABNORMAL, "connection lost".to_string());
            }
        };
        terms.remove(id);
        let _ = sink.close().await;
        let _ = on_event.send(event(json!({ "closed": [code, reason] })));
    });
    Ok(id)
}

/// A text message from the page (a resize) for the stream `id`.
#[tauri::command]
pub fn term_send(webview: tauri::Webview, terms: State<'_, Arc<Terms>>, id: u32, text: String) {
    terms.queue(webview.label(), id, Out::Text(text));
}

/// Input bytes from the page: the request's body, for the stream its `term-id` header names.
#[tauri::command]
pub fn term_input(webview: tauri::Webview, terms: State<'_, Arc<Terms>>, request: Request<'_>) -> Result<(), String> {
    let id = request.headers().get(ID_HEADER).and_then(|id| id.to_str().ok()).and_then(|id| id.parse::<u32>().ok()).ok_or("The stream's id is missing.")?;
    let bytes = match request.body() {
        InvokeBody::Raw(bytes) => bytes.clone(),
        // Where the webview has no binary IPC the bytes arrive as a JSON array.
        InvokeBody::Json(bytes) => serde_json::from_value(bytes.clone()).map_err(|_| "Input is bytes.")?,
    };
    terms.queue(webview.label(), id, Out::Binary(bytes));
    Ok(())
}

#[tauri::command]
pub fn term_close(webview: tauri::Webview, terms: State<'_, Arc<Terms>>, id: u32) {
    terms.queue(webview.label(), id, Out::Close);
}

/// The page says how many of this stream's bytes it has taken so far.
#[tauri::command]
pub fn term_ack(webview: tauri::Webview, terms: State<'_, Arc<Terms>>, id: u32, count: u64) {
    if let Ok(open) = terms.open.lock() {
        if let Some(stream) = open.get(&id).filter(|stream| stream.label == webview.label()) {
            let _ = stream.acked.send(count);
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn the_first_frame_is_the_token_with_the_session_and_its_size() {
        let frame: Value = serde_json::from_str(&first_frame("launch", &json!({ "sessionId": "s1", "cols": 120, "rows": 30, "extra": true })).unwrap()).unwrap();
        assert_eq!(frame, json!({ "token": "launch", "sessionId": "s1", "cols": 120, "rows": 30 }));
    }

    #[test]
    fn the_peer_chat_first_frame_is_the_token_with_the_machine_and_chat() {
        let frame: Value = serde_json::from_str(&peer_chat_first_frame("launch", &json!({ "machine": "m1", "chatId": "c1", "extra": true })).unwrap()).unwrap();
        assert_eq!(frame, json!({ "token": "launch", "machine": "m1", "chatId": "c1" }));
    }

    #[test]
    fn a_whole_number_written_as_a_float_is_a_size() {
        let frame: Value = serde_json::from_str(&first_frame("t", &json!({ "sessionId": "s", "cols": 80.0, "rows": 4096 })).unwrap()).unwrap();
        assert_eq!((frame["cols"].as_u64(), frame["rows"].as_u64()), (Some(80), Some(4096)));
    }

    #[test]
    fn a_session_id_may_be_200_utf16_units() {
        assert!(first_frame("t", &json!({ "sessionId": "x".repeat(200), "cols": 1, "rows": 1 })).is_ok());
        assert!(first_frame("t", &json!({ "sessionId": "x".repeat(201), "cols": 1, "rows": 1 })).is_err());
        // Each is two UTF-16 units.
        assert!(first_frame("t", &json!({ "sessionId": "\u{1F600}".repeat(101), "cols": 1, "rows": 1 })).is_err());
    }

    #[test]
    fn bad_params_are_refused() {
        for params in [
            Value::Null,
            json!("s1"),
            json!([]),
            json!({}),
            json!({ "cols": 120, "rows": 30 }),
            json!({ "sessionId": "", "cols": 120, "rows": 30 }),
            json!({ "sessionId": 7, "cols": 120, "rows": 30 }),
            json!({ "sessionId": "s1", "rows": 30 }),
            json!({ "sessionId": "s1", "cols": 0, "rows": 30 }),
            json!({ "sessionId": "s1", "cols": -1, "rows": 30 }),
            json!({ "sessionId": "s1", "cols": 120.5, "rows": 30 }),
            json!({ "sessionId": "s1", "cols": "120", "rows": 30 }),
            json!({ "sessionId": "s1", "cols": 120, "rows": 4097 }),
            json!({ "sessionId": "s1", "cols": 120, "rows": null }),
        ] {
            assert_eq!(first_frame("t", &params), Err(BAD_PARAMS), "{params}");
        }
    }
}

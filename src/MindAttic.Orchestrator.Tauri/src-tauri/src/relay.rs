//! The page's Bridge to UiHost's `/ui`, relayed by the shell (M.ORCH-T4168): the Rust counterpart of the Electron
//! kit's `socketRelay`, until the Tauri kit ships its own (M.COMP-T502). The page opens a connection with a Tauri
//! command and gets the host's frames on a channel; Rust holds the loopback WebSocket and adds the token to the
//! page's `session.hello` on the way out. The page never gets the token, the port or the socket's URL.
//! The chat pages reach ChatHost the same way through the chat_* commands (M.ORCH-T4721), found or started per
//! connect as Electron Main's `backends.chat` endpoint is.

use std::collections::HashMap;
use std::sync::atomic::{AtomicU32, Ordering};
use std::sync::Mutex;
use std::time::Duration;

use futures_util::{SinkExt, StreamExt};
use serde_json::{json, Value};
use tauri::ipc::Channel;
use tauri::State;
use tokio::sync::{mpsc, watch};
use tokio_tungstenite::tungstenite::protocol::CloseFrame;
use tokio_tungstenite::tungstenite::Message;

use mindattic_tauri_main::{Backends, Endpoint, Live};

// No setting holds these; they are this relay's limits, in one place.
const CONNECT_TIMEOUT: Duration = Duration::from_secs(5);
/// The kit's `DEFAULT_MAX_FRAME_BYTES`.
const MAX_FRAME_BYTES: usize = 4 * 1024 * 1024;
/// Frames handed to the page that it has not acknowledged; past it the relay stops reading the socket, so a page
/// that stopped reading backs up into UiHost, which answers a client too far behind with a snapshot.
const UNREAD_FRAMES: u64 = 1024;

const CLOSE_NORMAL: u16 = 1000;
const CLOSE_NO_STATUS: u16 = 1005;
const CLOSE_ABNORMAL: u16 = 1006;
const CLOSE_TOO_BIG: u16 = 1009;
const NOT_RUNNING: &str = "UiHost is not running yet.";
const NOT_OPENED: &str = "The connection to UiHost could not be opened.";
const CHAT_NOT_OPENED: &str = "The connection to ChatHost could not be opened.";

enum Out {
    Text(String),
    Close(u16, String),
}

struct Open {
    id: u32,
    out: mpsc::UnboundedSender<Out>,
    acked: watch::Sender<u64>,
}

/// One open connection per webview; opening again replaces it.
#[derive(Default)]
pub struct Relays {
    next: AtomicU32,
    open: Mutex<HashMap<String, Open>>,
}

impl Relays {
    /// Ends a webview's connection, when its window is gone.
    pub fn drop_for(&self, label: &str) {
        if let Ok(mut open) = self.open.lock() {
            open.remove(label);
        }
    }

    /// Queues a frame for the socket in the order the page sent it.
    fn queue(&self, label: &str, id: u32, frame: Out) {
        if let Ok(open) = self.open.lock() {
            if let Some(open) = open.get(label).filter(|open| open.id == id) {
                let _ = open.out.send(frame);
            }
        }
    }

    fn close(&self, label: &str, id: u32, code: Option<u16>, reason: Option<String>) {
        let reason: String = reason.unwrap_or_else(|| "renderer closed".into()).chars().take(120).collect();
        self.queue(label, id, Out::Close(client_close_code(code.unwrap_or(CLOSE_NORMAL)), reason));
    }

    /// The page says how many of this connection's frames it has taken so far.
    fn ack(&self, label: &str, id: u32, count: u64) {
        if let Ok(open) = self.open.lock() {
            if let Some(open) = open.get(label).filter(|open| open.id == id) {
                let _ = open.acked.send(count);
            }
        }
    }
}

/// The chat pages' connections to ChatHost, one per webview, kept apart from the Bridge's.
#[derive(Default)]
pub struct ChatRelays(Relays);

impl ChatRelays {
    pub fn drop_for(&self, label: &str) {
        self.0.drop_for(label);
    }
}

/// ChatHost, found from its discovery files or started, per chat connect.
pub struct ChatHost(pub Endpoint);

/// Sets `params.token` on a `session.hello` frame, replacing any the page put there. Any other frame, or text that
/// is not JSON, comes back unchanged.
fn with_hello_token(text: String, token: &str) -> String {
    if !text.contains("session.hello") {
        return text;
    }
    let Ok(mut message) = serde_json::from_str::<Value>(&text) else {
        return text;
    };
    if message.get("method").and_then(Value::as_str) != Some("session.hello") {
        return text;
    }
    match message.get_mut("params").and_then(Value::as_object_mut) {
        Some(params) => {
            params.insert("token".into(), json!(token));
            message.to_string()
        }
        None => text,
    }
}

/// A WebSocket client may close with 1000 or 3000 to 4999 only.
fn client_close_code(code: u16) -> u16 {
    if code == CLOSE_NORMAL || (3000..=4999).contains(&code) {
        code
    } else {
        CLOSE_NORMAL
    }
}

fn closed(code: u16, reason: &str) -> Value {
    json!({ "closed": [code, reason] })
}

/// Opens this webview's connection to UiHost and answers its id. Host frames arrive on `on_event` as `{ text }`,
/// the end of the connection as `{ closed: [code, reason] }`.
#[tauri::command]
pub async fn bridge_open(webview: tauri::Webview, backends: State<'_, Backends>, relays: State<'_, Relays>, on_event: Channel<Value>) -> Result<u32, String> {
    let live = backends.refresh_default().await.ok_or(NOT_RUNNING)?;
    open(&webview, &relays, live, on_event, NOT_OPENED).await
}

/// Opens this webview's connection to ChatHost, started first when none is live, and answers its id; its events are
/// the Bridge's.
#[tauri::command]
pub async fn chat_open(webview: tauri::Webview, chathost: State<'_, ChatHost>, relays: State<'_, ChatRelays>, on_event: Channel<Value>) -> Result<u32, String> {
    let live = chathost.0.find_or_start().await?;
    open(&webview, &relays.0, live, on_event, CHAT_NOT_OPENED).await
}

async fn open(webview: &tauri::Webview, relays: &Relays, live: Live, on_event: Channel<Value>, not_opened: &'static str) -> Result<u32, String> {
    // The error is not passed on: the page learns nothing about the socket.
    let (socket, _) = tokio::time::timeout(CONNECT_TIMEOUT, tokio_tungstenite::connect_async(live.url()))
        .await
        .map_err(|_| not_opened)?
        .map_err(|_| not_opened)?;
    let id = relays.next.fetch_add(1, Ordering::Relaxed) + 1;
    let (out, mut outbound) = mpsc::unbounded_channel::<Out>();
    let (acked, mut acks) = watch::channel(0u64);
    relays.open.lock().map_err(|_| not_opened)?.insert(webview.label().to_string(), Open { id, out, acked });
    let token = live.token;
    tauri::async_runtime::spawn(async move {
        let (mut sink, mut stream) = socket.split();
        let mut delivered = 0u64;
        let (code, reason) = loop {
            let reading = delivered.saturating_sub(*acks.borrow()) < UNREAD_FRAMES;
            tokio::select! {
                frame = outbound.recv() => match frame {
                    Some(Out::Text(text)) if text.len() > MAX_FRAME_BYTES => break (CLOSE_TOO_BIG, "frame too big".to_string()),
                    Some(Out::Text(text)) => {
                        if sink.send(Message::text(with_hello_token(text, &token))).await.is_err() {
                            break (CLOSE_ABNORMAL, "connection lost".to_string());
                        }
                    }
                    Some(Out::Close(code, reason)) => {
                        let _ = sink.send(Message::Close(Some(CloseFrame { code: code.into(), reason: reason.into() }))).await;
                    }
                    // Replaced by a newer connection, or the window is gone: nobody is left to tell.
                    None => {
                        let _ = sink.close().await;
                        return;
                    }
                },
                message = stream.next(), if reading => match message {
                    Some(Ok(Message::Text(text))) => {
                        delivered += 1;
                        if on_event.send(json!({ "text": text.as_str() })).is_err() {
                            let _ = sink.close().await;
                            return;
                        }
                    }
                    Some(Ok(Message::Close(frame))) => break frame.map_or((CLOSE_NO_STATUS, String::new()), |frame| (frame.code.into(), frame.reason.to_string())),
                    Some(Ok(_)) => {}
                    Some(Err(_)) | None => break (CLOSE_ABNORMAL, "connection lost".to_string()),
                },
                changed = acks.changed(), if !reading => {
                    if changed.is_err() {
                        let _ = sink.close().await;
                        return;
                    }
                }
            }
        };
        let _ = sink.close().await;
        let _ = on_event.send(closed(code, &reason));
    });
    Ok(id)
}

#[tauri::command]
pub fn bridge_send(webview: tauri::Webview, relays: State<'_, Relays>, id: u32, text: String) {
    relays.queue(webview.label(), id, Out::Text(text));
}

#[tauri::command]
pub fn bridge_close(webview: tauri::Webview, relays: State<'_, Relays>, id: u32, code: Option<u16>, reason: Option<String>) {
    relays.close(webview.label(), id, code, reason);
}

#[tauri::command]
pub fn bridge_ack(webview: tauri::Webview, relays: State<'_, Relays>, id: u32, count: u64) {
    relays.ack(webview.label(), id, count);
}

#[tauri::command]
pub fn chat_send(webview: tauri::Webview, relays: State<'_, ChatRelays>, id: u32, text: String) {
    relays.0.queue(webview.label(), id, Out::Text(text));
}

#[tauri::command]
pub fn chat_close(webview: tauri::Webview, relays: State<'_, ChatRelays>, id: u32, code: Option<u16>, reason: Option<String>) {
    relays.0.close(webview.label(), id, code, reason);
}

#[tauri::command]
pub fn chat_ack(webview: tauri::Webview, relays: State<'_, ChatRelays>, id: u32, count: u64) {
    relays.0.ack(webview.label(), id, count);
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn hello_gets_the_shells_token_in_place_of_the_pages() {
        let hello = json!({ "jsonrpc": "2.0", "id": 1, "method": "session.hello", "params": { "token": "page", "role": "tauri" } }).to_string();
        let sent: Value = serde_json::from_str(&with_hello_token(hello, "shell")).unwrap();
        assert_eq!(sent["params"], json!({ "token": "shell", "role": "tauri" }));
        assert_eq!(sent["id"], json!(1));
    }

    #[test]
    fn other_frames_are_untouched() {
        for text in [
            r#"{"jsonrpc":"2.0","id":2,"method":"state.subscribe","params":{"note":"session.hello"}}"#,
            r#"{"jsonrpc":"2.0","id":3,"method":"session.hello"}"#,
            "session.hello but not JSON",
            r#"{"jsonrpc":"2.0","id":4,"method":"cmd.x","params":{}}"#,
        ] {
            assert_eq!(with_hello_token(text.to_string(), "shell"), text);
        }
    }

    #[test]
    fn a_page_may_close_with_normal_or_application_codes_only() {
        assert_eq!(client_close_code(1000), 1000);
        assert_eq!(client_close_code(4001), 4001);
        assert_eq!(client_close_code(1006), 1000);
        assert_eq!(client_close_code(5000), 1000);
    }
}

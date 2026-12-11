//! The page's named streams to UiHost (M.ORCH-T4170, M.ORCH-T4789), relayed by the Tauri kit's streams (M.ORCH-T4364):
//! `term` to `/term`, whose first frame is the token with the page's sessionId and size (the mirror of `termFirstFrame`
//! in the Electron app's `shared/termWire.ts`), and `peer-chat` to `/peer-chat`, whose first frame is the token with
//! the machine and chat (peerChatWire.ts). The kit sends it, relays the socket both ways unchanged (protocol.md
//! section 6) and keeps the token, the port and the socket's URL from the page.

use mindattic_tauri_main::{Stream, StreamFrame};
use serde_json::{json, Value};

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

const BAD_PARAMS: &str = "A terminal stream needs a sessionId, cols and rows.";
const BAD_PEER_CHAT_PARAMS: &str = "A peer chat stream needs a machine and a chatId.";

/// A CLI page's terminal, on UiHost.
pub fn term() -> Stream {
    Stream::new(TERM_STREAM, TERM_PATH).max_message_bytes(MAX_MESSAGE_BYTES).first_frame(|token, params| text(first_frame(token, params)))
}

/// A chat with a peer machine, on UiHost.
pub fn peer_chat() -> Stream {
    Stream::new(PEER_CHAT_STREAM, PEER_CHAT_PATH)
        .max_message_bytes(PEER_CHAT_MAX_MESSAGE_BYTES)
        .first_frame(|token, params| text(peer_chat_first_frame(token, params)))
}

fn text(frame: Result<String, &'static str>) -> Result<Option<StreamFrame>, String> {
    frame.map(|frame| Some(StreamFrame::Text(frame))).map_err(String::from)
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

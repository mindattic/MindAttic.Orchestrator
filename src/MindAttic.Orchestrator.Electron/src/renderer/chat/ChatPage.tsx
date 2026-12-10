import { Button, EmptyState } from "@mindattic/electron-react";
import { memo, useEffect, useState } from "react";
import type { ChatPermissionDecision } from "../../shared/chat-contract";
import { ThinkingBlock } from "./blocks/ThinkingBlock";
import { Composer } from "./composer/Composer";
import { turnMarkdown } from "./markdown/links";
import { StreamingMarkdown } from "./markdown/StreamingMarkdown";
import { MessageList } from "./MessageList";
import type { TranscriptItem, TurnBlock } from "./model/transcript";
import { TodoPanel } from "./TodoPanel";
import { PlanApproval } from "./tools/PlanTool";
import { ToolCard } from "./tools/ToolCard";
import { useTranscript, type SentMessage } from "./useTranscript";
import "./chat.css";

export interface ChatPageProps {
  /** ChatHost's chat: the tab's id in the tabs slice. */
  readonly chatId: string;
  /** Shown until the chat names itself. */
  readonly title: string;
  /** The first message, when this page sent it. */
  readonly sent?: SentMessage;
}

/** A ChatHost chat (M.ORCH-T4691): its transcript from seq 1, live, in a centred column. */
export function ChatPage({ chatId, title, sent }: ChatPageProps) {
  const { transcript, error, noteSent } = useTranscript(chatId, sent);
  return (
    <div className="orch-chat" data-testid="chat-page">
      <div className="orch-chat__header">
        <span className="orch-chat__title">{transcript.title ?? title}</span>
        {transcript.model && <span className="orch-chat__meta">{transcript.model}</span>}
        {transcript.streaming && <span className="orch-chat__meta">Working...</span>}
      </div>
      {error ? (
        <EmptyState title="Chat unavailable" description={error} />
      ) : (
        <MessageList items={transcript.items} renderItem={(item) => <ChatRow chatId={chatId} item={item} />} />
      )}
      <TodoPanel todos={transcript.todos} />
      <Composer key={chatId} chatId={chatId} transcript={transcript} onSent={noteSent} />
    </div>
  );
}

/** Memoised (M.ORCH-T4695): the reducer keeps every row it did not touch, so only changed rows render again. */
const ChatRow = memo(function ChatRow({ chatId, item }: { readonly chatId: string; readonly item: TranscriptItem }) {
  switch (item.kind) {
    case "user":
      return (
        <div className="orch-chat__user">
          {item.text ?? <span className="orch-chat__meta">A message sent from elsewhere</span>}
        </div>
      );
    case "assistant":
      return (
        <div className="orch-chat__turn">
          {item.blocks.map((block) => (
            <TurnBlockView key={`${block.type}:${block.id}`} chatId={chatId} block={block} />
          ))}
          <CopyTurn text={turnMarkdown(item.blocks)} />
        </div>
      );
    case "footer":
      return (
        <div className="orch-chat__footer">
          {[
            `$${item.costUsd.toFixed(4)}`,
            `${(item.durationMs / 1000).toFixed(1)} s`,
            `${item.usage.input.toLocaleString()} in`,
            `${item.usage.output.toLocaleString()} out`,
            item.usage.cacheRead > 0 ? `${item.usage.cacheRead.toLocaleString()} cached` : null,
            item.stopReason && item.stopReason !== "end_turn" ? item.stopReason : null,
          ]
            .filter(Boolean)
            .join(" · ")}
        </div>
      );
    case "notice":
      return <div className={`orch-chat__notice orch-chat__notice--${item.tone}`}>{item.text}</div>;
  }
});

/** Memoised like ChatRow: a streaming turn renders only the block the delta changed. */
const TurnBlockView = memo(function TurnBlockView({ chatId, block }: { readonly chatId: string; readonly block: TurnBlock }) {
  switch (block.type) {
    case "text":
      return <StreamingMarkdown text={block.text} />;
    case "thinking":
      return <ThinkingBlock chatId={chatId} block={block} />;
    case "tool":
      return <ToolCard tool={block} />;
    case "permission":
      if (block.toolName === "ExitPlanMode")
        return <PlanApproval chatId={chatId} requestId={block.id} input={block.input} decision={block.decision} />;
      return (
        <div className="orch-chat__placeholder">
          Permission for <span className="orch-chat__placeholder-name">{block.title ?? block.toolName}</span>{" "}
          <span className="orch-chat__meta">{decisionText(block.decision)}</span>
        </div>
      );
    case "question":
      return (
        <div className="orch-chat__placeholder">
          {block.questions.map((q) => q.header || q.question).join(" · ")}{" "}
          <span className="orch-chat__meta">
            {block.answers === undefined ? "waiting for an answer" : block.answers === null ? "cancelled" : "answered"}
          </span>
        </div>
      );
  }
});

/** Copies the turn's answer as markdown (M.ORCH-T3666); hidden while the turn has no text. */
function CopyTurn({ text }: { readonly text: string }) {
  const [copied, setCopied] = useState(false);
  useEffect(() => {
    if (!copied) return;
    const timer = setTimeout(() => {
      setCopied(false);
    }, 1500);
    return () => {
      clearTimeout(timer);
    };
  }, [copied]);
  if (!text) return null;
  const copy = () => {
    void navigator.clipboard.writeText(text).then(() => {
      setCopied(true);
    });
  };
  return (
    <div className="orch-chat__turn-actions">
      <Button size="sm" variant="tool" label={copied ? "Copied" : "Copy"} onClick={copy} />
    </div>
  );
}

function decisionText(decision: ChatPermissionDecision | null): string {
  switch (decision) {
    case null:
      return "waiting";
    case "allow":
      return "allowed";
    case "allowAlways":
      return "always allowed";
    case "deny":
      return "denied";
  }
}

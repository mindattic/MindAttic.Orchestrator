import { Button, EmptyState } from "@mindattic/electron-react";
import { memo, useEffect, useMemo, useRef, useState } from "react";
import { PermissionCard } from "./asks/PermissionCard";
import { QuestionCard } from "./asks/QuestionCard";
import { ThinkingBlock } from "./blocks/ThinkingBlock";
import { CliWelcome } from "./CliChrome";
import { CliModeContext, CliVerboseContext } from "./cliContext";
import { transcriptStatus } from "./cliMode";
import { Composer } from "./composer/Composer";
import { turnMarkdown } from "./markdown/links";
import { StreamingMarkdown } from "./markdown/StreamingMarkdown";
import { MessageList } from "./MessageList";
import type { TranscriptItem, TurnBlock } from "./model/transcript";
import { TodoPanel } from "./TodoPanel";
import { PlanApproval } from "./tools/PlanTool";
import { ToolCard } from "./tools/ToolCard";
import { chartHeightFor } from "../terminal/usageChart";
import { UsageStrip } from "../terminal/UsageStrip";
import { useTranscript, type SentMessage } from "./useTranscript";
import "./chat.css";

export interface ChatPageProps {
  /** ChatHost's chat: the tab's id in the tabs slice. */
  readonly chatId: string;
  /** Shown until the chat names itself. */
  readonly title: string;
  /** The first message, when this page sent it. */
  readonly sent?: SentMessage;
  /** This chat's login, for the usage chart under the composer (WPF's TerminalUsageChart); omitted for a peer chat
   * opened from another machine, which has no local chart data (M.ORCH-T4698). */
  readonly login?: string;
  /** Claude-CLI mode (M.ORCH-T5510, the CliLite window): no header or chart, a terminal's look, a status line for a footer. */
  readonly cli?: boolean;
  /** Told the chat's state whenever it changes (M.ORCH-T5526): busy, asking or idle, from the transcript. */
  readonly onStatus?: (status: "busy" | "asking" | "idle") => void;
  /** The chat's folder, for CLI mode's status line. */
  readonly cwd?: string;
}

/** A ChatHost chat (M.ORCH-T4691): its transcript from seq 1, live, in a centred column. */
export function ChatPage({ chatId, title, sent, login, cli = false, cwd, onStatus }: ChatPageProps) {
  const { transcript, error, noteSent, hasOlder, loadOlder } = useTranscript(chatId, sent);
  const status = transcriptStatus(transcript);
  useEffect(() => {
    onStatus?.(status);
  }, [onStatus, status]);
  const page = useRef<HTMLDivElement>(null);
  const [chartHeight, setChartHeight] = useState(0);
  // Ctrl+O's verbose mode (M.ORCH-T5521): every tool's whole output, until Ctrl+O again.
  const [verbose, setVerbose] = useState(false);
  const verboseValue = useMemo(
    () => ({
      verbose,
      toggle: () => {
        setVerbose((was) => !was);
      },
    }),
    [verbose],
  );

  useEffect(() => {
    const element = page.current;
    if (!element) return;
    const resized = new ResizeObserver(() => {
      setChartHeight(chartHeightFor(element.clientHeight));
    });
    resized.observe(element);
    return () => {
      resized.disconnect();
    };
  }, []);

  return (
    <CliModeContext.Provider value={cli}>
      <CliVerboseContext.Provider value={verboseValue}>
      <div className={cli ? "orch-chat orch-chat--cli" : "orch-chat"} data-testid="chat-page" ref={page}>
        {!cli && (
          <div className="orch-chat__header">
            <span className="orch-chat__title">{transcript.title ?? title}</span>
            {transcript.model && <span className="orch-chat__meta">{transcript.model}</span>}
            {transcript.streaming && <span className="orch-chat__meta">Working...</span>}
          </div>
        )}
        {cli && !error && transcript.items.length === 0 && <CliWelcome cwd={cwd} />}
      {error ? (
          <EmptyState title="Chat unavailable" description={error} />
        ) : (
          <MessageList
            items={transcript.items}
            renderItem={(item) => <ChatRow chatId={chatId} item={item} />}
            hasOlder={hasOlder}
            onLoadOlder={loadOlder}
          />
        )}
        <TodoPanel todos={transcript.todos} />
        <Composer key={chatId} chatId={chatId} transcript={transcript} onSent={noteSent} cli={cli} cwd={cwd} />
        {!cli && login && <UsageStrip login={login} height={chartHeight} />}
      </div>
      </CliVerboseContext.Provider>
    </CliModeContext.Provider>
  );
}

/** Memoised (M.ORCH-T4695): the reducer keeps every row it did not touch, so only changed rows render again. */
const ChatRow = memo(function ChatRow({ chatId, item }: { readonly chatId: string; readonly item: TranscriptItem }) {
  switch (item.kind) {
    case "user":
      return (
        <div className="orch-chat__user">
          {item.text ?? <span className="orch-chat__meta">A message sent from elsewhere</span>}
          {item.images.length > 0 && (
            <div className="orch-chat__user-images">
              {item.images.map((src, i) => (
                <img
                  key={i}
                  className="orch-chat__user-image"
                  src={src}
                  alt={`Image ${String(i + 1)} sent with this message`}
                />
              ))}
            </div>
          )}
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
const TurnBlockView = memo(function TurnBlockView({
  chatId,
  block,
}: {
  readonly chatId: string;
  readonly block: TurnBlock;
}) {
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
      return <PermissionCard chatId={chatId} block={block} />;
    case "question":
      return <QuestionCard chatId={chatId} block={block} />;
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
      <Button size="sm" variant="tool" onClick={copy}>
        {copied ? "Copied" : "Copy"}
      </Button>
    </div>
  );
}

import { Chip } from "@mindattic/electron-react";
import type { ChatQueuedMessage } from "../../../shared/chat-contract";
import { chatClient } from "../useTranscript";
import { queueChipLabel } from "./keys";

/** Messages sent while Claude works, waiting for the turn to end (M.ORCH-T3673); removing a chip dequeues it. */
export function QueueChips({ chatId, queue }: { readonly chatId: string; readonly queue: readonly ChatQueuedMessage[] }) {
  if (queue.length === 0) return null;
  return (
    <div className="orch-composer__queue" data-testid="chat-queue">
      <span className="orch-chat__meta">Queued</span>
      {queue.map((message) => (
        <Chip
          key={message.messageId}
          title={message.text}
          removeLabel="Cancel queued message"
          onRemove={() => {
            void chatClient(chatId).dequeue({ chatId, messageId: message.messageId }).catch(() => undefined);
          }}
        >
          {queueChipLabel(message)}
        </Chip>
      ))}
    </div>
  );
}

import { Select } from "@mindattic/electron-react";
import { useEffect, useState } from "react";
import type { ChatModel } from "../../../shared/chat-contract";
import { chatClient } from "../useTranscript";
import { modelOptions, pickModel } from "./footer";

export interface ModelPickerProps {
  readonly chatId: string;
  /** The model in use, as the last `model.changed` or `session.init` said; null before either. */
  readonly model: string | null;
  readonly disabled: boolean;
  readonly onError: (message: string) => void;
}

/** The chat's model (M.ORCH-T3676): ChatHost's `chat.models`, switched with `chat.setModel`; follows `model.changed`. */
export function ModelPicker({ chatId, model, disabled, onError }: ModelPickerProps) {
  const [models, setModels] = useState<readonly ChatModel[]>([]);

  // Asking for models starts the chat's process (M.ORCH-T5436), so only once the picker is reached.
  const [wanted, setWanted] = useState(false);
  const want = () => {
    setWanted(true);
  };

  useEffect(() => {
    if (!wanted) return;
    let live = true;
    chatClient(chatId)
      .models(chatId)
      .then((list) => {
        if (live) setModels(list);
      })
      .catch(() => undefined);
    return () => {
      live = false;
    };
  }, [chatId, wanted]);

  return (
    <Select
      className="orch-composer__picker"
      options={modelOptions(models, model)}
      value={model}
      placeholder="Model"
      disabled={disabled}
      title="Model"
      aria-label="Model"
      onFocus={want}
      onClick={want}
      emptyText="No models yet"
      onValueChange={(next) => {
        pickModel(chatClient(chatId), chatId, model, next).catch((e: unknown) => {
          onError(e instanceof Error ? e.message : String(e));
        });
      }}
    />
  );
}

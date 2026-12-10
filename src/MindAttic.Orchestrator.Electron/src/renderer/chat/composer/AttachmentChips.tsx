import { Chip } from "@mindattic/electron-react";
import { attachmentTitle, thumbnailSrc, type ComposerAttachment } from "./attachments";

/** The images and files waiting to go with the next message (M.ORCH-T3674): an image shows its thumbnail; removing a chip drops it. */
export function AttachmentChips({
  attachments,
  onRemove,
}: {
  readonly attachments: readonly ComposerAttachment[];
  readonly onRemove: (id: string) => void;
}) {
  if (attachments.length === 0) return null;
  return (
    <div className="orch-composer__attachments" data-testid="chat-attachments">
      {attachments.map((attachment) => (
        <Chip
          key={attachment.id}
          title={attachmentTitle(attachment)}
          removeLabel={`Remove ${attachment.name}`}
          icon={
            attachment.kind === "image" ? (
              <img className="orch-composer__thumb" src={thumbnailSrc(attachment)} alt="" />
            ) : undefined
          }
          onRemove={() => {
            onRemove(attachment.id);
          }}
        >
          {attachment.name}
        </Chip>
      ))}
    </div>
  );
}

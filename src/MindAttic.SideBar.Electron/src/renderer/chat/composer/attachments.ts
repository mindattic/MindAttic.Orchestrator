import type { ChatAttachment } from "../../../shared/chat-contract";

/**
 * An attachment chip waiting in the composer (M.ORCH-T3674): an image pasted, dropped or picked, sent as an image block,
 * or a file dropped or picked, sent by its path as an @path mention. `id` tells chips apart for removal.
 */
export type ComposerAttachment =
  | {
      readonly id: string;
      readonly kind: "image";
      readonly name: string;
      readonly mediaType: string;
      readonly dataBase64: string;
      readonly bytes: number;
    }
  | { readonly id: string; readonly kind: "file"; readonly name: string; readonly path: string };

/** What the composer knows of a pasted, dropped or picked file before reading it. */
export interface IncomingFile {
  readonly name: string;
  /** The MIME type the browser gave it; "" when it gave none. */
  readonly type: string;
  readonly size: number;
  /** Its local path, when the shell gives one (a pasted clipboard image has none). */
  readonly path?: string;
}

/** The image types ChatHost takes (its Attachments.ts); another image goes as a file when it has a path. */
export const imageMediaTypes: readonly string[] = ["image/png", "image/jpeg", "image/gif", "image/webp"];

/** The largest image the composer reads: ChatHost's default image limit (Core's PromptImageMaxKB), 5 MB. */
export const imageMaxBytes = 5 * 1024 * 1024;

/** The most chips one message holds. */
export const attachmentLimit = 20;

/** How a file is attached: read as an image, sent by path, or refused with why. */
export type AttachmentPlan =
  | { readonly kind: "image" }
  | { readonly kind: "file"; readonly path: string }
  | { readonly kind: "refused"; readonly reason: string };

function kb(bytes: number): string {
  return Math.ceil(bytes / 1024).toString();
}

/**
 * How `file` is attached: a PNG, JPEG, GIF or WebP image within `maxBytes` is read as an image; anything else with a
 * path goes by its path (inside the chat's folder or not, M.ORCH-T4854); an image too large or of another type with no
 * path, and a file without a path, are refused with a message the composer shows.
 */
export function attachmentPlan(file: IncomingFile, maxBytes: number = imageMaxBytes): AttachmentPlan {
  const name = file.name || "The pasted image";
  if (imageMediaTypes.includes(file.type)) {
    if (file.size === 0) return { kind: "refused", reason: `${name} is empty.` };
    if (file.size <= maxBytes) return { kind: "image" };
    return { kind: "refused", reason: `${name} is ${kb(file.size)} KB; a chat's images are held to ${kb(maxBytes)} KB.` };
  }
  if (file.path) return { kind: "file", path: file.path };
  if (file.type.startsWith("image/")) {
    return { kind: "refused", reason: `${name} is ${file.type}; a chat takes PNG, JPEG, GIF and WebP images.` };
  }
  return { kind: "refused", reason: `${name} has no path here, so it can't be attached.` };
}

let nextId = 0;

/** A fresh chip id. */
export function attachmentId(): string {
  nextId += 1;
  return `att-${nextId.toString()}`;
}

/** An image chip from its bytes in base64; a pasted image with no name is "Pasted image". */
export function imageAttachment(name: string, mediaType: string, dataBase64: string, bytes: number): ComposerAttachment & { kind: "image" } {
  return { id: attachmentId(), kind: "image", name: name || "Pasted image", mediaType, dataBase64, bytes };
}

/** A file chip named by the path's last part. */
export function fileAttachment(path: string): ComposerAttachment {
  const name = path.split(/[\\/]/).filter((part) => part !== "").pop() ?? path;
  return { id: attachmentId(), kind: "file", name, path };
}

function same(a: ComposerAttachment, b: ComposerAttachment): boolean {
  if (a.kind === "file" && b.kind === "file") return a.path.toLowerCase() === b.path.toLowerCase();
  if (a.kind === "image" && b.kind === "image") return a.mediaType === b.mediaType && a.dataBase64 === b.dataBase64;
  return false;
}

/**
 * `list` with `incoming` added after it, skipping one already there (the same path, or the same image) and refusing
 * past `limit` chips; `refused` says what was left out.
 */
export function addAttachments(
  list: readonly ComposerAttachment[],
  incoming: readonly ComposerAttachment[],
  limit: number = attachmentLimit,
): { readonly list: readonly ComposerAttachment[]; readonly refused: string | null } {
  const next = [...list];
  let over = 0;
  for (const attachment of incoming) {
    if (next.some((kept) => same(kept, attachment))) continue;
    if (next.length >= limit) {
      over += 1;
      continue;
    }
    next.push(attachment);
  }
  const refused = over === 0 ? null : `A message holds ${limit.toString()} attachments; ${over.toString()} more were left out.`;
  return { list: next, refused };
}

/** `list` without the chip `id`. */
export function removeAttachment(list: readonly ComposerAttachment[], id: string): readonly ComposerAttachment[] {
  return list.filter((attachment) => attachment.id !== id);
}

/** The chips as chat.send's attachments, in order; undefined when there are none. */
export function attachmentsPayload(list: readonly ComposerAttachment[]): ChatAttachment[] | undefined {
  if (list.length === 0) return undefined;
  return list.map((attachment) =>
    attachment.kind === "image"
      ? { kind: "image", mediaType: attachment.mediaType, dataBase64: attachment.dataBase64 }
      : { kind: "file", path: attachment.path },
  );
}

/** An image chip's thumbnail source. */
export function thumbnailSrc(attachment: ComposerAttachment & { kind: "image" }): string {
  return `data:${attachment.mediaType};base64,${attachment.dataBase64}`;
}

/** A chip's hover text: an image's name and size, a file's path. */
export function attachmentTitle(attachment: ComposerAttachment): string {
  return attachment.kind === "image" ? `${attachment.name} (${kb(attachment.bytes)} KB)` : attachment.path;
}

/** `bytes` in base64, in chunks so a large image doesn't overflow the call stack. */
export function base64Of(bytes: Uint8Array): string {
  let binary = "";
  const chunk = 0x8000;
  for (let i = 0; i < bytes.length; i += chunk) {
    binary += String.fromCharCode(...bytes.subarray(i, i + chunk));
  }
  return btoa(binary);
}

const kept = new Map<string, readonly ComposerAttachment[]>();

/** The chips waiting in a chat's composer, kept for the session like its draft. */
export function getAttachments(chatId: string): readonly ComposerAttachment[] {
  return kept.get(chatId) ?? [];
}

export function setAttachments(chatId: string, list: readonly ComposerAttachment[]): void {
  if (list.length === 0) kept.delete(chatId);
  else kept.set(chatId, list);
}

/** The clipboard's images as Files (Alt+V, M.ORCH-T5511), read through the async Clipboard API; [] when it holds none. */
export async function clipboardImageFiles(clipboard: Pick<Clipboard, "read"> = navigator.clipboard): Promise<File[]> {
  const files: File[] = [];
  for (const item of await clipboard.read()) {
    const type = item.types.find((t) => t.startsWith("image/"));
    if (!type) continue;
    const blob = await item.getType(type);
    const ext = type.slice("image/".length).replace("jpeg", "jpg").replace(/\+.*$/, "");
    files.push(new File([blob], `pasted-image-${String(files.length + 1)}.${ext}`, { type }));
  }
  return files;
}

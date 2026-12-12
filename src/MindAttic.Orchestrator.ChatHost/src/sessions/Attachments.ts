import { createHash, randomUUID } from "node:crypto";
import fs from "node:fs/promises";
import path from "node:path";
import type { SDKUserMessage } from "@anthropic-ai/claude-agent-sdk";
import { BridgeError } from "@mindattic/electron-bridge";
import type { ChatAttachment } from "../protocol/chat-rpc.js";

export type UserContent = SDKUserMessage["message"]["content"];

export interface AttachmentOptions {
  /** The chat's folder: a file inside it is mentioned by its path from here, one outside it by its full path. */
  readonly cwd: string;
  /** Where images are kept, as Core's PromptImages keeps a queued prompt's: `<sha256>.<ext>`. */
  readonly imagesDir: string;
  /** The largest image taken, in bytes. */
  readonly imageMaxBytes: number;
}

/** The largest image taken unless told otherwise: Core's PromptImageMaxKB default. */
export const defaultImageMaxBytes = 5 * 1024 * 1024;

const imageExtensions = { "image/png": "png", "image/jpeg": "jpg", "image/gif": "gif", "image/webp": "webp" } as const;
type ImageMediaType = keyof typeof imageExtensions;

function refused(message: string): BridgeError {
  return new BridgeError("refused", message);
}

function isImageMediaType(mediaType: string): mediaType is ImageMediaType {
  return Object.hasOwn(imageExtensions, mediaType);
}

async function keep(file: string, bytes: Buffer): Promise<void> {
  try {
    await fs.access(file);
    return;
  } catch {
    // Not kept yet.
  }
  await fs.mkdir(path.dirname(file), { recursive: true });
  const temp = `${file}.${randomUUID()}.tmp`;
  await fs.writeFile(temp, bytes);
  try {
    await fs.rename(temp, file);
  } catch (err) {
    await fs.rm(temp, { force: true });
    try {
      await fs.access(file);
    } catch {
      throw err;
    }
  }
}

async function image(mediaType: string, dataBase64: string, options: AttachmentOptions): Promise<{ mediaType: ImageMediaType; data: string }> {
  if (!isImageMediaType(mediaType)) {
    throw refused(`A chat takes PNG, JPEG, GIF and WebP images; this one is ${mediaType || "of no type"}.`);
  }
  const data = dataBase64.replace(/\s+/g, "");
  const maxKB = Math.floor(options.imageMaxBytes / 1024).toString();
  if (!/^[A-Za-z0-9+/]+={0,2}$/.test(data)) throw refused("The image is empty or isn't base64.");
  if (data.length / 4 > options.imageMaxBytes / 3 + 1) throw refused(`The image is too large; a chat's images are held to ${maxKB} KB.`);
  const bytes = Buffer.from(data, "base64");
  if (bytes.length === 0) throw refused("The image is empty.");
  if (bytes.length > options.imageMaxBytes) {
    throw refused(`The image is ${Math.floor(bytes.length / 1024).toString()} KB; a chat's images are held to ${maxKB} KB.`);
  }
  const sha256 = createHash("sha256").update(bytes).digest("hex");
  await keep(path.join(options.imagesDir, `${sha256}.${imageExtensions[mediaType]}`), bytes);
  return { mediaType, data: bytes.toString("base64") };
}

/** `file` as a path from `cwd` with forward slashes; refused unless it is there and inside `cwd`, links followed. */
export async function relativeInside(cwd: string, file: string): Promise<string> {
  let root: string;
  let real: string;
  try {
    root = await fs.realpath(cwd);
    real = await fs.realpath(path.resolve(cwd, file));
  } catch {
    throw refused(`${file} isn't a file or folder here.`);
  }
  const relative = path.relative(root, real);
  if (relative === "" || relative.startsWith("..") || path.isAbsolute(relative)) {
    throw refused(`${file} is outside the chat's folder, so it can't be attached.`);
  }
  return relative.split(path.sep).join("/");
}

/**
 * How `file` is named in the message (M.ORCH-T4854): its path from `cwd` when inside the chat's folder, else its full path,
 * with forward slashes either way, so a file dropped from Downloads or the desktop reaches Claude too. Refused only when
 * it isn't there.
 */
export async function attachedPath(cwd: string, file: string): Promise<string> {
  try {
    return await relativeInside(cwd, file);
  } catch (err) {
    let real: string;
    try {
      real = await fs.realpath(path.resolve(cwd, file));
    } catch {
      throw err;
    }
    return real.split(path.sep).join("/");
  }
}

function mention(relative: string): string {
  return /\s/.test(relative) ? `@"${relative}"` : `@${relative}`;
}

/**
 * A message's content from its text and attachments: an image is kept and sent as a base64 image block before the
 * text, a file becomes an `@path` mention after the text (relative inside the chat's folder, full outside it). Throws a
 * `refused` BridgeError for an image of another type or over the size limit, and for a file that isn't there.
 */
export async function userContent(text: string, attachments: readonly ChatAttachment[], options: AttachmentOptions): Promise<UserContent> {
  const images: { mediaType: ImageMediaType; data: string }[] = [];
  const mentions: string[] = [];
  for (const attachment of attachments) {
    if (attachment.kind === "image") {
      images.push(await image(attachment.mediaType, attachment.dataBase64, options));
    } else {
      const at = mention(await attachedPath(options.cwd, attachment.path));
      if (!mentions.includes(at) && !text.split(/\s+/).includes(at)) mentions.push(at);
    }
  }
  const said = [text.trim() === "" ? "" : text, mentions.join(" ")].filter((part) => part !== "").join("\n\n");
  if (images.length === 0) return said;
  return [
    ...images.map((i) => ({ type: "image" as const, source: { type: "base64" as const, media_type: i.mediaType, data: i.data } })),
    ...(said === "" ? [] : [{ type: "text" as const, text: said }]),
  ];
}

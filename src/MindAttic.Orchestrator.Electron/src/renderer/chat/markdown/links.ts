import { DEEP_LINK_SCHEME, parseDeepLink, type DeepLinkAction } from "../../../shared/deeplink";
import type { TurnBlock } from "../model/transcript";

/**
 * Where a link in Claude's answer goes (M.ORCH-T3666): an orchestrator:// link the app opens itself, an http(s) link
 * the default browser opens, or nowhere. No other scheme (file:, javascript:, mailto:, another app's) is followed.
 */
export type LinkDestination =
  | { readonly kind: "app"; readonly action: DeepLinkAction }
  | { readonly kind: "browser"; readonly url: string }
  | { readonly kind: "inert" };

const INERT: LinkDestination = { kind: "inert" };

export function linkDestination(href: string): LinkDestination {
  const text = href.trim();
  const scheme = /^([A-Za-z][A-Za-z0-9+.-]*):/.exec(text)?.[1]?.toLowerCase();
  if (scheme === DEEP_LINK_SCHEME) {
    const action = parseDeepLink(text);
    return action ? { kind: "app", action } : INERT;
  }
  if (scheme !== "http" && scheme !== "https") return INERT;
  try {
    return { kind: "browser", url: new URL(text).href };
  } catch {
    return INERT;
  }
}

/** A turn's answer as its markdown, for the per-message Copy button: its text blocks, a blank line apart. */
export function turnMarkdown(blocks: readonly TurnBlock[]): string {
  return blocks
    .flatMap((block) => (block.type === "text" && block.text.trim() ? [block.text.trim()] : []))
    .join("\n\n");
}

import { MarkdownView, openLinkExternally } from "@mindattic/electron-react/rich";
import { useShell } from "@mindattic/electron-shell";
import { memo, useCallback } from "react";
import { openDeepLink } from "../../app/deepLinks";
import { linkDestination } from "./links";

/** The app's own link scheme, kept by the kit's MarkdownView so orchestrator:// links reach follow (M.ORCH-T4693). */
const APP_LINK_SCHEMES = ["orchestrator"] as const;

/**
 * A text block of Claude's answer as GitHub-flavoured markdown (M.ORCH-T3666), on the kit's MarkdownView: as the text
 * grows only its last block is parsed again, an unclosed fence shows as code, and fences are highlighted with a
 * language label and a Copy button. Links go through linkDestination: orchestrator:// in the app, http(s) to the
 * browser, anything else nowhere. Memoised on the text so a row re-rendering for another block leaves it alone.
 */
export const StreamingMarkdown = memo(function StreamingMarkdown({ text }: { readonly text: string }) {
  const { registry } = useShell();
  const follow = useCallback(
    (href: string) => {
      const destination = linkDestination(href);
      switch (destination.kind) {
        case "app":
          openDeepLink(registry, destination.action);
          return;
        case "browser":
          openLinkExternally(destination.url);
          return;
        case "inert":
          return;
      }
    },
    [registry],
  );
  return <MarkdownView className="orch-chat__text" source={text} linkSchemes={APP_LINK_SCHEMES} onLink={follow} />;
});

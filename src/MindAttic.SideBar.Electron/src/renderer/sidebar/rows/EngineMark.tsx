import { markedEngine } from "../engine";

/** The engine a CLI's or chat's row runs when it isn't Claude (M.ORCH-T5620), as a chip. */
export function EngineMark({ provider }: { readonly provider: string | null | undefined }) {
  const engine = markedEngine(provider);
  if (engine === undefined) return null;
  return (
    <span className="orch-engine-chip" title={`Runs ${engine}`}>
      {engine}
    </span>
  );
}

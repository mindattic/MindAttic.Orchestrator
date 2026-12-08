import { Badge, EmptyState } from "@mindattic/electron-react";
import { host } from "../host";
import { agentsSummary, type AgentsSlice } from "./work";
import "./work.css";

/** The Agents view over an agents slice: each login's agents not retired, running first, as Core orders them. */
export function AgentsView({ slice }: { readonly slice: AgentsSlice }) {
  const logins = slice.logins.filter((entry) => entry.agents.length > 0);
  if (logins.length === 0) return <EmptyState title="No agents" description="No login has an agent that isn't retired." />;
  return (
    <div className="orch-work" data-testid="agents-view">
      <p className="orch-work__note">{agentsSummary(slice)}</p>
      {logins.map((entry) => (
        <section key={entry.login} className="orch-work__group" aria-label={entry.login}>
          <h3 className="orch-work__heading">{entry.login}</h3>
          <ul className="orch-work__list">
            {entry.agents.map((agent) => (
              <li key={agent.key} className="orch-work__row" title={agent.tip} data-testid="agent-row">
                <Badge kind={agent.isRunning ? "good" : "neutral"}>{agent.state}</Badge>
                <span className="orch-work__repo">{agent.role}</span>
                <span className="orch-work__line">{agent.line}</span>
                <span className="orch-work__note">{agent.heartbeat}</span>
              </li>
            ))}
          </ul>
        </section>
      ))}
    </div>
  );
}

/** panel/agents: WPF's Agents panel from the agents slice. */
export function AgentsPanel() {
  const slice = host.useHostState("agents");
  return slice ? <AgentsView slice={slice} /> : <EmptyState title="Agents" description="Connecting to the backend..." />;
}

import { Checkbox, Select, Textbox } from "@mindattic/electron-react";
import { ticketLevels, type TicketFilter, type TicketTreeSlice, statusesOf } from "./ticketNodes";

const ALL = "";

const optionsOf = (values: readonly string[], all: string) => [{ value: ALL, label: all }, ...values.map((value) => ({ value, label: value }))];

/** The filters over the tree (repo, status, level, approved) and find by id; Enter in find opens a ticket id typed whole. */
export function TicketFilters({
  slice,
  filter,
  onChange,
  onFind,
}: {
  readonly slice: TicketTreeSlice | undefined;
  readonly filter: TicketFilter;
  readonly onChange: (filter: TicketFilter) => void;
  readonly onFind: (text: string) => void;
}) {
  return (
    <div className="orch-ticket-filters" role="search" aria-label="Ticket filters">
      <Textbox
        type="search"
        clearable
        placeholder="Find by ID or name"
        aria-label="Find by ID"
        value={filter.find}
        onValueChange={(find) => { onChange({ ...filter, find }); }}
        onKeyDown={(event) => {
          if (event.key === "Enter") onFind(filter.find);
        }}
      />
      <Select aria-label="Repo" options={optionsOf((slice?.repos ?? []).map((repo) => repo.repo), "All repos")} value={filter.repo ?? ALL} onValueChange={(repo) => { onChange({ ...filter, repo: repo || null }); }} />
      <Select aria-label="Status" options={optionsOf(statusesOf(slice), "Any status")} value={filter.status ?? ALL} onValueChange={(status) => { onChange({ ...filter, status: status || null }); }} />
      <Select aria-label="Level" options={optionsOf(ticketLevels, "Any level")} value={filter.level ?? ALL} onValueChange={(level) => { onChange({ ...filter, level: level || null }); }} />
      <Checkbox checked={filter.approvedOnly} onCheckedChange={(approvedOnly) => { onChange({ ...filter, approvedOnly }); }}>
        Approved only
      </Checkbox>
    </div>
  );
}

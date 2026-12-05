# Applying the M.ORCH-T2914 chapter to Dissertation.LeaseFencedAgentMesh

1. Rename `chapters/10-conclusion.md` to `chapters/11-conclusion.md` (git mv). In it, change `# Chapter 10: Conclusion` to `# Chapter 11: Conclusion` and `## 10.1 Summary` to `## 11.1 Summary`. At the end of the summary paragraph, before "None of it is yet measured.", add: "Chapter 10 extends the single writer from the state that must be held once to the interface state that must be seen alike, as a design."
2. Copy `10-interface-state.md` (beside this file) to `chapters/10-interface-state.md`.
3. `academic.json`: `"body": [ "0[1-9]-*.md", "1[01]-*.md" ]` and note "Body is chapters 01 to 11; ...".
4. `README.md` table: add `| `10-interface-state.md` | Chapter 10: One Interface on Many Machines (research pass, M.ORCH-T2914) |` and change the conclusion row to `| `11-conclusion.md` | Chapter 11: Conclusion (moved material) |`.
5. `docs/SPEC.md`: "ten chapters" -> "eleven chapters"; chapters table: add row `| 10 | One interface on many machines | drafted from the M.ORCH-T2914 research pass (design only) |`, conclusion row becomes 11; change log row `| 2026-12-04 | Chapter 10 added: replicating operator interface state across the mesh (design, cited); Conclusion renumbered 11 | M.ORCH-T2914 |`.
6. `docs/RELEASE.md`: "all ten chapters drafted" -> "all eleven chapters drafted".
7. `chapters/80-references.md`: add, alphabetically:

Automerge. (n.d.). *Welcome to Automerge*; *Conflicts.* Retrieved 4 December 2026, from https://automerge.org/docs/hello/ and https://automerge.org/docs/reference/documents/conflicts/

Boulanger, J.-S., Kienzle, J., & Verbrugge, C. (2006). Comparing interest management algorithms for massively multiplayer games. In *Proceedings of 5th ACM SIGCOMM Workshop on Network and System Support for Games (NetGames '06)*. ACM. https://doi.org/10.1145/1230040.1230069

Ellis, C. A., & Gibbs, S. J. (1989). Concurrency control in groupware systems. In *Proceedings of the 1989 ACM SIGMOD International Conference on Management of Data (SIGMOD '89)* (pp. 399–407). ACM. https://doi.org/10.1145/67544.66963

Fette, I., & Melnikov, A. (2011). *The WebSocket Protocol* (RFC 6455). https://www.rfc-editor.org/rfc/rfc6455

Fiedler, G. (2015a, January 5). *State synchronization.* Gaffer On Games. https://gafferongames.com/post/state_synchronization/

Fiedler, G. (2015b, January 4). *Snapshot compression.* Gaffer On Games. https://gafferongames.com/post/snapshot_compression/

Kleppmann, M., Wiggins, A., van Hardenberg, P., & McGranaghan, M. (2019). Local-first software: You own your data, in spite of the cloud. In *Proceedings of the 2019 ACM SIGPLAN International Symposium on New Ideas, New Paradigms, and Reflections on Programming and Software (Onward! 2019)* (pp. 154–178). ACM. https://doi.org/10.1145/3359591.3359737

Leach, B. (2017, February 22). *Designing robust and predictable APIs with idempotency.* Stripe. https://stripe.com/blog/idempotency

Microsoft. (n.d.). *ASP.NET Core SignalR configuration.* Microsoft Learn. Retrieved 4 December 2026, from https://learn.microsoft.com/en-us/aspnet/core/signalr/configuration

Nielsen, J. (1993). *Response times: The 3 important limits.* Nielsen Norman Group. https://www.nngroup.com/articles/response-times-3-important-limits/ (Excerpted from *Usability engineering*, Academic Press, 1993.)

Shapiro, M., Preguiça, N., Baquero, C., & Zawirski, M. (2011). Conflict-free replicated data types. In *Stabilization, Safety, and Security of Distributed Systems (SSS 2011)*, Lecture Notes in Computer Science 6976 (pp. 386–400). Springer. https://doi.org/10.1007/978-3-642-24550-3_29

Tailscale. (n.d.). *DERP servers.* Retrieved 4 December 2026, from https://tailscale.com/kb/1232/derp-servers

Wallace, E. (2019, October 16). *How Figma's multiplayer technology works.* Figma. https://www.figma.com/blog/how-figmas-multiplayer-technology-works/

Yjs. (n.d.). *Introduction.* Retrieved 4 December 2026, from https://docs.yjs.dev/

8. `chapters/90-appendix-verification-ledger.md`: append

## A.3 Interface-state replication sources (M.ORCH-T2914, 4 December 2026)

Chapter 10 cites fourteen works beyond those of A.1 and A.2, and re-uses six at the levels recorded there (Lamport, 1978; Kulkarni et al., 2014; Helland, 2012; Anderson, 2020; Donenfeld, 2017, by way of Section 7.2; and the research log). The pass used four levels. **Text-read:** the page's own text was returned and read. **Tool-read:** the page was retrieved, but read through a fetching tool's summary of it; the two quotations in Chapter 10 (Wallace, 2019; and the paraphrased Automerge self-description) were returned by that tool as verbatim and must be re-opened before more is quoted. **Abstract-read:** an abstract or a search record of it was read. **Record:** the bibliographic record was checked on Crossref on 4 December 2026; the paper was not opened. Publisher and HAL pages for the CRDT and clock papers refused automated access, and PDF text extraction was again unavailable.

**Text-read (1).** Microsoft (n.d.), SignalR configuration: the keepalive, timeout and stateful-reconnect defaults.

**Tool-read (10).** Wallace (2019); Fiedler (2015a); Fiedler (2015b); Kleppmann et al. (2019), the web version of the essay (DOI, pages and venue checked on Crossref); Automerge (n.d.), both pages; Yjs (n.d.); Leach (2017); Fette and Melnikov (2011), RFC 6455, the first part of the document (abstract, ordering of fragments, Ping and Pong); Tailscale (n.d.), DERP servers; Nielsen (1993), whose attribution of the limits to Miller (1968) and Card et al. (1991) is his, not checked. All are web documents; Wallace, Fiedler and Leach are vendor or practitioner articles, not peer reviewed.

**Abstract-read (1).** Boulanger, Kienzle and Verbrugge (2006): the claims (cheap tile-based filtering approximates visibility-based filtering; obstacle-aware filtering cuts updates by up to six times) come from a search engine's rendering of the abstract; the PDF was retrieved and could not be read.

**Record (2).** Shapiro et al. (2011), cited for the standard state-based and operation-based characterisation, not quoted; Ellis and Gibbs (1989), cited for originating operational transformation.

**Not reached.** Valve's *Source Multiplayer Networking* page (HTTP 403); no claim about Source-engine tick or interpolation figures is made. Vector clocks (Fidge, 1988; Mattern, 1989) are mentioned in the Orchestrator note only, not in this chapter.

9. `references/VERIFICATION.md`: add a section "Interface-state replication (M.ORCH-T2914, 4 December 2026)" saying Chapter 10 cites fourteen further works, recorded in Appendix A, Section A.3: one text-read, ten read through a fetching tool's summary, one at abstract level, two at record level.
10. `references/UNRETRIEVED.md`: add "## 4. Interface-state replication (M.ORCH-T2914)": Shapiro et al. (2011) and Ellis & Gibbs (1989) at record level; Boulanger et al. (2006) at abstract level (PDF not extractable); Valve, *Source Multiplayer Networking* (403), not cited.
11. Commit message ending "(M.ORCH-T2914)", push to origin main.

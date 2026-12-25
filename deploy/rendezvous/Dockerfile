# The mesh rendezvous in a container (M.ORCH-T5181, docs/electron/rendezvous-runbook.md "Docker"). The build context is the
# published linux-x64 folder, not the repo:
#   tools/publish-rendezvous.ps1 -Runtime linux-x64
#   docker build -f deploy/rendezvous/Dockerfile -t mindattic-rendezvous artifacts/rendezvous/linux-x64
# The publish is self-contained, so the image needs only the runtime's native libraries (libssl3, libicu).
FROM mcr.microsoft.com/dotnet/runtime-deps:10.0

# Key, certificates, rosters and the presence snapshot: mount a volume here. A new named volume takes this owner and mode.
RUN install -d -o "$APP_UID" -g "$APP_UID" -m 0700 /etc/mindattic/rendezvous
VOLUME ["/etc/mindattic/rendezvous"]

# A publish made on Windows carries no execute bit.
COPY --chmod=0755 . /app/

USER $APP_UID
WORKDIR /etc/mindattic/rendezvous
EXPOSE 7446/tcp 7446/udp

# root.cer, rendezvous.cer and rendezvous.key default to the volume. "keygen" as the only argument makes the key there.
ENTRYPOINT ["/app/MindAttic.Orchestrator.Rendezvous"]
CMD ["--snapshot", "/etc/mindattic/rendezvous/presence.json"]

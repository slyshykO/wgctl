# wgctl — Project Summary and Implementation Plan

**Date:** November 29, 2026  
**Status:** Agreed concept; implementation and storage details to be finalized during the MVP  
**Implementation language:** F# (.NET Native AOT)

## 1. Goal

Build a **small CLI utility for managing a self-hosted WireGuard VPN**. Its purpose is to eliminate manual key generation, configuration editing, client onboarding/removal, and ad-hoc checks of client activity.

Context:

- An existing **VPS is accessible over SSH** and currently runs an **OpenVPN server**.
- The main pain point with OpenVPN is inconvenient client, certificate/key, and configuration management.
- Client devices include Windows, general-purpose Linux, and **embedded Linux computers**, including ARM32 devices running Buildroot/BusyBox.
- F# Native AOT has already been used successfully on an STM32MP154. The `linux-musl-arm` target was chosen to avoid a glibc version mismatch; `zig cc` is being explored to simplify cross-compilation and libc compatibility.
- Tailscale's ease of use is appealing, **but its full architecture, P2P connectivity, and extra infrastructure are not required**.

**Success criterion:** Administer the VPN with a handful of predictable commands, without manually editing WireGuard configuration files.

## 2. Final Architecture Decisions

1. **Use WireGuard rather than OpenVPN** for the new network. The existing OpenVPN service can remain in place during migration.
2. Use **one VPS** as the central WireGuard server and router between VPN clients: a *hub-and-spoke* topology.
3. Use **SSH as the management channel**. Do not introduce an HTTP API, web dashboard, public management port, or separate authentication system.
4. **`wgctl` is a standalone F# Native AOT CLI application.** It can run on the administrator's Windows/Linux machine and perform remote operations over SSH. Running it directly on the VPS should also be supported.
5. The VPS uses **standard WireGuard and Linux tools** (`wg`, `ip`, and `wg-quick` where appropriate). **Installing `wgctl` on the VPS is optional.**
6. The MVP requires **no Docker, database server, custom long-running daemon, GUI, or client-side agent**.
7. A **TUI is optional future work**; first deliver a complete CLI. Basic interactive prompts, confirmations, and tables are fine in the CLI.
8. Clients use **standard WireGuard**. Embedded Linux devices only need suitable WireGuard kernel support and minimal system tooling. Do not implement a VPN protocol or encryption engine.
9. The initial version does **not** implement P2P, NAT traversal, STUN, DERP, SSO, automatic mesh networking, or a cloud control plane.
10. **Do not build a generic WireGuard/OpenVPN abstraction in the MVP.** Focus exclusively on WireGuard.

### Topology

```text
 Administrator (Windows / Linux)
   wgctl (F# Native AOT)
          |
          | SSH (existing access)
          v
 VPS (Linux)
   wg / ip / wg-quick
   wg0: 10.77.0.1/24        example subnet
   WireGuard UDP
          |
          +---- Windows           10.77.0.2
          +---- SigmaStar/ARMv7   10.77.0.3
          +---- STM32MP154        10.77.0.4
          +---- another Linux     10.77.0.5
```

VPN clients initiate connections to the VPS. Traffic between clients is routed through it. **There is no requirement to route all clients' internet traffic through the VPN**: by default, a route to the VPN subnet (split tunneling) is sufficient. Addresses and the subnet shown above are examples only.

## 3. Command-Line Interface (MVP)

The syntax below is a **proposed interface**, not a list of existing commands:

```sh
wgctl init                            # Set up / verify the VPN on the VPS
wgctl add camera-01                   # Create a client, assign an IP, generate keys
wgctl add board-02 --pubkey <KEY>     # Register an existing public key
wgctl list                            # Known clients: name, IP, key, state
wgctl status                          # Handshakes, endpoints, traffic counters
wgctl remove camera-01                # Revoke access and remove a peer
wgctl export camera-01                # Save the client's configuration
```

Named VPS connection profiles could be supported so an SSH target does not have to be entered each time, for example `wgctl --server home-vps list`.

### Expected behavior

| Command | Behavior |
|---|---|
| `init` | Check WireGuard availability, permissions, UDP port, IP forwarding, firewall, and `wg0` configuration. With explicit confirmation, perform initial setup. Must not destroy an existing configuration. |
| `add NAME` | Validate that the name is unique; allocate an unused VPN IP; generate client keys; add the peer to the persistent server configuration and running WireGuard interface; store client metadata. |
| `add --pubkey` | Register a peer whose keypair was created on the device. The server does not need the client's private key. |
| `list` | Show stored peers, assigned VPN IPs, administrative enabled/disabled state, and a concise indication of recent activity. |
| `status` | Read `wg show` data and display the latest handshake time, endpoint, and received/transmitted traffic. |
| `remove NAME` | Remove the peer from both the running and persistent server configurations. Release or reserve the IP according to a defined policy. Require confirmation. |
| `export NAME` | Produce a standard WireGuard `.conf` for Linux/Windows **only if the client's private key is available in local secure storage**. |

**After the MVP:** `disable/enable`, `check --all` (active ICMP/TCP reachability checks), `rotate-key`, `tui`, and streamlined embedded-client installation over SSH.

### Example client configuration

```ini
[Interface]
PrivateKey = <PRIVATE_KEY_ON_CLIENT>
Address = 10.77.0.3/32

[Peer]
PublicKey = <SERVER_PUBLIC_KEY>
Endpoint = vpn.example.net:51820
AllowedIPs = 10.77.0.0/24
PersistentKeepalive = 25
```

Not every client needs `PersistentKeepalive`. It may be useful for devices behind NAT/CGNAT. A value of `25` seconds is common but should be configurable, especially where cellular data use matters. DNS configuration is optional for the MVP.

## 4. Implementation and Code Organization

```text
src/
  Wgctl.Core/          Network/peer/IP models and validation
  Wgctl.WireGuard/     WireGuard config generation/parsing and key handling
  Wgctl.Transport/     SSH and local command execution
  Wgctl.Cli/           Argument parsing, tables, interactive prompts
```

These are **logical modules**, not necessarily separate assemblies. For the MVP, they can live in one F# project to avoid unnecessary complexity.

- **Transport:** Execute a limited set of commands either locally or on the VPS through an installed SSH client. The MVP does not require implementing SSH or deploying an SSH server. Carefully validate and quote all arguments to avoid command injection.
- **WireGuard backend:** Use the standard `wg show`, `wg set` / `wg syncconf`, `wg-quick`, and `ip` utilities. Do not write a custom VPN engine or a Netlink wrapper initially.
- **CLI:** Conventional arguments, actionable errors, and readable tables. Do not commit to a TUI framework yet.
- **Native AOT:** Prioritize `win-x64` and `linux-x64` builds; then validate `linux-arm` / `linux-musl-arm` (ARMv7) and, if needed, ARM64. `zig cc` is a build-time tool for managing toolchains and libc compatibility, **not** an application runtime dependency. Verify actual Native AOT package and native-library compatibility with real builds.

### Applying changes without disrupting other VPN connections

- Update peers on the running WireGuard interface with `wg set`, or synchronize differences with `wg syncconf`.
- Independently persist the configuration **to disk**, so changes survive a VPS reboot.
- `wg syncconf` expects configuration in the format understood by **`wg`**. If the source file is a `wg-quick` config, convert it first with `wg-quick strip`.
- Serialize write operations and use locks, temporary files, validation, and atomic replacement to avoid races or corrupted state.
- Do not depend on `SaveConfig=true` in `wg-quick`; it can overwrite a configuration managed by `wgctl` when the interface is shut down.

### Reporting reachability and activity

WireGuard does **not provide an authoritative boolean “online” state**. A recent `latest-handshakes` value reports the last key exchange, not guaranteed connectivity right now. The MVP should expose honest raw fields: `last handshake`, `endpoint`, `rx`, and `tx`. An optional “recently active” indicator should be clearly labeled as an inference. Active ICMP/TCP probing can be added as a separate optional command.

## 5. Storage and Key Management

The final storage format is **not yet agreed upon**. A simple recommended division is:

- **On the VPS:** `wg0.conf` plus a small `peers.json` registry containing peer names, IPs, public keys, creation times, and administrative state. This allows multiple administrator machines to manage the same network without installing `wgctl` on the VPS. An alternative is to store metadata as comments managed by `wgctl` inside the configuration, without a separate registry.
- **On the administrator's machine:** Store client private keys and/or full exports securely if `wgctl add` generates keypairs on the administrator's machine.
- **On an embedded client:** When registering with an existing public key, generate and retain the private key **on the device**. In that case, another machine cannot export the complete client configuration unless it has access to that key.
- **Server private key:** Generate and store it on the VPS; do not print it to logs or send it over SSH unnecessarily.

Minimum security requirements:

1. Never place private keys in process arguments, `ps` output, shell history, or diagnostic logs.
2. Use mode `0600` for private-key files on Linux; restrict Windows access with appropriate ACLs or secure storage.
3. Continue using the existing SSH authentication. Run privileged remote commands through an explicitly configured `sudo` path, preferably with least-privilege permissions.
4. Protect `remove`, firewall changes, and initial `init` against accidental loss of SSH access to the VPS.
5. Back up the configuration before modifications; do not store client private keys on the VPS without a specific reason.

## 6. Implementation Roadmap

### Phase 0 — Minimal test environment

- Deploy WireGuard on the VPS **alongside OpenVPN**, using a different UDP port and a non-overlapping VPN subnet.
- Verify firewall rules, UDP reachability, forwarding between clients, and automatic WireGuard startup after a reboot.
- Connect two clients using standard WireGuard configurations; confirm they can communicate through the VPS.

**Done when:** Two clients communicate through the VPS without affecting the existing OpenVPN service.

### Phase 1 — Useful CLI, no TUI

- Implement the F# CLI with SSH and local execution backends.
- Implement `init` (initially as safe diagnostics, then guarded setup), `add`, `list`, `status`, `remove`, and `export`.
- Add keypair generation, IP allocation, and client configuration generation.
- Parse `wg show` output and implement atomic persistence of the server configuration.
- Provide clear errors for unreachable SSH, missing `wg`, insufficient permissions, IP conflicts, invalid configurations, or missing private keys.

**Done when:** From Windows or Linux, an administrator can create a peer with one command, obtain a `.conf`, connect it, and remove it without manually editing the VPS.

### Phase 2 — Reliability and embedded Linux

- Verify F# Native AOT publishing and execution on the intended architectures.
- Test an ARMv7/Buildroot client using `wg` and `ip` (or `wg-quick` where available). Do not require `systemd` on the client.
- Support `add --pubkey` so an embedded device can generate and retain its own private key.
- Test VPS reboot recovery, `wg0` restoration, command idempotency, and recovery from interrupted configuration changes.
- Add tests for configuration generation, IP allocation, parsing of `wg` output, and safe SSH command construction.

**Done when:** An embedded client connects using regular WireGuard, with no custom agent required on the board.

### Phase 3 — Convenience features, only if needed

- Add `disable/enable`, `check`, configuration diagnostics (`doctor`), QR codes, and key rotation.
- Add interactive CLI peer selection and confirmations, or a TUI with peer lists and live statistics.
- Optionally add deployment/enrollment of embedded clients over SSH; **automatic onboarding is not required for the MVP**.

## 7. Intentionally Out of Scope

- Implementing OpenVPN or WireGuard as network protocols.
- Tailscale client compatibility, mesh/P2P networking, or direct connections through NAT.
- A persistent control-plane service, web dashboard, HTTP API, OAuth, or SSO.
- Docker, Kubernetes, centralized database services, or mandatory agents on devices.
- A custom Windows VPN driver or custom GUI client; standard WireGuard is used on Windows.
- Sending all client internet traffic through the VPS by default.

## 8. Open Decisions Before Implementation

These are **not blockers to an initial prototype**, but should be documented and eventually settled:

1. **Where to store the peer registry:** A JSON file on the VPS (current recommendation), a local registry, or managed comments in `wg0.conf`.
2. **Where to generate client keys:** On the administrator machine for easy export, or on the end device for better protection. Ideally support both flows.
3. **Which SSH backend to use:** Prefer invoking the system `ssh` executable in the MVP to minimize dependencies.
4. **How to persist and synchronize `wg0.conf`:** Apply `wg set` and then save to disk, or generate a config and use `wg syncconf`. The runtime and persistent states must remain consistent.
5. **How aggressive `init` should be:** Fully configure firewall/NAT automatically, or perform diagnostics first and apply changes only after explicit confirmation.
6. **Whether DNS names are needed:** Static VPN IPs are sufficient for the MVP; internal DNS can come later.

## 9. MVP Acceptance Criteria

- [ ] `wgctl` runs on a Windows or Linux administrator machine and manages the VPS over SSH.
- [ ] Only standard WireGuard/Linux components are needed on the VPS; there is no custom management service.
- [ ] `add` allocates a unique IP, registers the peer, and creates a valid client configuration automatically.
- [ ] `list` and `status` show known devices and actual WireGuard telemetry without claiming an unsupported definitive “online” state.
- [ ] `remove` revokes a device's access without bringing down other peers.
- [ ] Configuration changes survive a VPS reboot.
- [ ] Two clients can communicate through the VPS, including an embedded Linux device using standard WireGuard.
- [ ] Private keys do not appear in logs and are not sent to the VPS unnecessarily.
- [ ] Basic workflows do not require a GUI, web server, Docker, or a separate client agent.

---

**Final direction:** `wgctl` is a small **SSH-first CLI written in F# Native AOT**, designed to administer a single WireGuard server on an existing VPS. Deliver six reliable commands and safe key/configuration management first; consider a TUI, active reachability checks, and automated embedded deployment only if they prove useful.

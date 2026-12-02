# Dev container

A sandbox for working on this repo with Claude Code (or anything else you don't fully trust).

## What it does

- **Filesystem:** the container sees only this repo (at the same path as on the host). No home directory, no
  `~/.ssh`, no `~/.claude` from the host, no Docker socket.
- **Network:** default-deny. `init-firewall.sh` runs on every start, before anything else, and only allows what
  [`firewall-allowlist.txt`](firewall-allowlist.txt) lists: the Anthropic API, NuGet, the Aspire dashboard and
  OPC PLC on the host, and the S7 test PLC. Everything else (GitHub, PyPI, arbitrary hosts, IPv6) is rejected.
- **No root:** the user `ubuntu` is not in `sudo`; it may run `sudo /usr/local/bin/init-firewall.sh` with no
  arguments and nothing else, so it cannot turn the firewall off or widen it. Script and list are baked into the
  image, so editing them in the workspace changes nothing until you rebuild.
- **Host git stays safe:** `.git/hooks` and `.git/config` are mounted read-only. Otherwise the container could plant
  a hook or `core.fsmonitor` command that runs on the host the next time you use git there.
- **Claude Code:** telemetry, error reporting, auto-update and other nonessential traffic are off. Update it by
  rebuilding the image. Its login and settings live in a Docker volume, not in your host `~/.claude`.

## Your editor setup

The container has the same Neovim, lazygit, fish and Node versions as the host, plus fd, ripgrep, fzf, bat, eza
and fastfetch. Your user name and home path are the same as on the host, so absolute paths in Mason's shims work.

On every start, `sync-host-config.sh` copies these from read-only host mounts into the container:

| Host                              | What                                                    |
|-----------------------------------|---------------------------------------------------------|
| `~/.config/nvim`                  | LazyVim config                                          |
| `~/.local/share/nvim`             | plugins, Mason packages, Treesitter parsers (~2 GB)     |
| `~/.dotnet/tools`                 | global .NET tools (`dotnet-easydotnet` for easy-dotnet) |
| `~/.config/fish`, `~/.config/lazygit` | shell and lazygit config                            |
| `/usr/share/cachyos-fish-config`  | mounted read-only as is                                 |

It's a copy on purpose: config, plugins and Mason binaries all run on your host too, so nothing in the container
may change them. Edits you make in the container are overwritten on the next start, so make config changes on
the host. Install or update plugins and Mason packages on the host as well (GitHub is blocked in here), then
restart the container.

Known gaps:
- Copilot doesn't work: its token (`~/.config/github-copilot`) isn't copied and GitHub is blocked.
- Mason's Python tools (flake8, cmakelang) are venvs pointing at the host's Python 3.14 and don't run.
- The container keeps its own fish history; yours isn't shared.

## What it does not do

- **Your code still goes to Anthropic.** That is how Claude Code works; the container limits what it can reach
  and touch, not what it sends to the API.
- **Your editor setup is readable.** Anything in the copied directories is visible to the container (and so to
  Claude). Keep secrets out of them.
- **The workspace is writable.** Anything the container writes (csproj, `Directory.Build.targets`, scripts,
  `.zed/debug.json`) runs on the host if you build or run it there. Review diffs before building on the host, or
  build only in the container.
- **DNS** to the configured resolver is open, which is a (slow, small) channel out.
- **Commit and push from the host.** `.git/config` is read-only and GitHub is blocked, on purpose.

## Use

- VS Code: "Dev Containers: Reopen in Container".
- CLI: `npx @devcontainers/cli up --workspace-folder .` then
  `npx @devcontainers/cli exec --workspace-folder . claude`.

First start: log in with `claude` (`/login`). Telemetry for the app goes to `host.docker.internal:4317`, so start
`tools/telemetry/compose.yaml` on the host as usual.

Need another host? Add it to `firewall-allowlist.txt` and rebuild. If NuGet restores start failing in a long
session (its CDN moved), run `sudo init-firewall.sh` again.

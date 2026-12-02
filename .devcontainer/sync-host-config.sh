#!/usr/bin/env bash
# Copies your editor setup from the read-only host mounts under /mnt/host (see devcontainer.json) into the
# container's home, on every start. A copy, not a mount: nothing in here can change the config, plugins or Mason
# binaries your host runs. Changes made in the container are overwritten on the next start.
set -euo pipefail

copy() {
    [[ -d $1 ]] || return 0
    mkdir -p "$2"
    rsync -a --delete "$1/" "$2/"
}

copy /mnt/host/config/nvim "$HOME/.config/nvim"
copy /mnt/host/share/nvim "$HOME/.local/share/nvim"
copy /mnt/host/config/fish "$HOME/.config/fish"
copy /mnt/host/config/lazygit "$HOME/.config/lazygit"
# Global .NET tools, e.g. dotnet-easydotnet, which easy-dotnet.nvim runs as its C# language server.
copy /mnt/host/dotnet-tools "$HOME/.dotnet/tools"

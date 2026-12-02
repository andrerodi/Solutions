# Sandbox for working on AndRod.Solutions with Claude Code: .NET 10 SDK, Claude Code, your editor setup (LazyVim,
# lazygit, fish), and an outbound firewall (init-firewall.sh) that only lets the container reach an allowlist.
# See README.md.
FROM mcr.microsoft.com/dotnet/sdk:10.0-noble

# Same user name, uid and home as on the host (devcontainer.json passes them), so the absolute paths in your
# copied editor setup (Mason's shims, plugin paths) resolve the same way in here.
ARG USERNAME=ubuntu
ARG USER_UID=1000

# Same versions as on the host.
ARG NVIM_VERSION=0.12.6
ARG LAZYGIT_VERSION=0.66.3
ARG FISH_VERSION=4.9.3
ARG NODE_VERSION=26.13.1
ARG FASTFETCH_VERSION=2.71.0

ENV DEBIAN_FRONTEND=noninteractive
RUN apt-get update \
    && apt-get install -y --no-install-recommends \
        sudo git less ripgrep fd-find bat eza fzf jq curl ca-certificates dnsutils rsync unzip xz-utils \
        build-essential procps man-db \
        iptables ipset iproute2 aggregate \
    && ln -s /usr/bin/fdfind /usr/local/bin/fd \
    && ln -s /usr/bin/batcat /usr/local/bin/bat \
    && rm -rf /var/lib/apt/lists/*

RUN curl -fsSL "https://github.com/neovim/neovim/releases/download/v${NVIM_VERSION}/nvim-linux-x86_64.tar.gz" \
        | tar -xz -C /opt \
    && ln -s /opt/nvim-linux-x86_64/bin/nvim /usr/local/bin/nvim \
    && curl -fsSL "https://github.com/jesseduffield/lazygit/releases/download/v${LAZYGIT_VERSION}/lazygit_${LAZYGIT_VERSION}_linux_x86_64.tar.gz" \
        | tar -xz -C /usr/local/bin lazygit \
    && curl -fsSL "https://github.com/fish-shell/fish-shell/releases/download/${FISH_VERSION}/fish-${FISH_VERSION}-linux-x86_64.tar.xz" \
        | tar -xJ -C /usr/local/bin \
    && echo /usr/local/bin/fish >> /etc/shells \
    && curl -fsSL "https://nodejs.org/dist/v${NODE_VERSION}/node-v${NODE_VERSION}-linux-x64.tar.xz" \
        | tar -xJ -C /usr/local --strip-components=1 --exclude='*.md' --exclude=LICENSE \
    && curl -fsSL -o /tmp/fastfetch.deb \
        "https://github.com/fastfetch-cli/fastfetch/releases/download/${FASTFETCH_VERSION}/fastfetch-linux-amd64.deb" \
    && dpkg -i /tmp/fastfetch.deb \
    && rm /tmp/fastfetch.deb

# Turn the base image's "ubuntu" user into yours.
RUN if [ "${USERNAME}" != ubuntu ]; then \
        usermod -l "${USERNAME}" -d "/home/${USERNAME}" -m ubuntu && groupmod -n "${USERNAME}" ubuntu; \
    fi \
    && usermod -u "${USER_UID}" -s /usr/local/bin/fish "${USERNAME}"

# The firewall script is owned by root and lives outside the workspace, so nothing running as $USERNAME
# (Claude Code included) can change it. The user may run exactly this script with sudo and nothing else.
COPY init-firewall.sh /usr/local/bin/init-firewall.sh
COPY firewall-allowlist.txt /etc/devcontainer/firewall-allowlist.txt
RUN chmod 0755 /usr/local/bin/init-firewall.sh \
    && chmod 0644 /etc/devcontainer/firewall-allowlist.txt \
    && gpasswd -d "${USERNAME}" sudo \
    && echo "${USERNAME} ALL=(root) NOPASSWD: /usr/local/bin/init-firewall.sh \"\"" > /etc/sudoers.d/firewall \
    && chmod 0440 /etc/sudoers.d/firewall

# Volumes mounted here (see devcontainer.json) must exist and belong to the user, or Docker creates them as root.
RUN mkdir -p /home/${USERNAME}/.claude /home/${USERNAME}/.nuget/packages /home/${USERNAME}/.local/share/fish \
        /home/${USERNAME}/.local/share/nvim /home/${USERNAME}/.local/state /home/${USERNAME}/.config \
    && chown -R "${USERNAME}:${USERNAME}" /home/${USERNAME}

USER ${USERNAME}
WORKDIR /home/${USERNAME}

# Claude Code (native installer). Updates come from rebuilding the image, not from the running container:
# the firewall does not allow the download host.
RUN curl -fsSL https://claude.ai/install.sh | bash
ENV PATH="/home/${USERNAME}/.local/bin:/home/${USERNAME}/.dotnet/tools:${PATH}"

ENV SHELL=/usr/local/bin/fish \
    EDITOR=nvim \
    DOTNET_CLI_TELEMETRY_OPTOUT=1 \
    DOTNET_NOLOGO=1 \
    DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE=1 \
    # Claude Code: talk to the API only. No auto-updater, telemetry, error reporting or other nonessential traffic.
    DISABLE_AUTOUPDATER=1 \
    DISABLE_TELEMETRY=1 \
    DISABLE_ERROR_REPORTING=1 \
    CLAUDE_CODE_DISABLE_NONESSENTIAL_TRAFFIC=1

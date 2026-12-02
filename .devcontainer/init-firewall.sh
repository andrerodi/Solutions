#!/usr/bin/env bash
# Default-deny outbound firewall for the dev container. Allows loopback, DNS to the configured resolvers, replies
# to established connections, and what /etc/devcontainer/firewall-allowlist.txt lists. Everything else is rejected.
# Takes no arguments on purpose: the user may run it with sudo, so it must not accept anything that widens it.
set -euo pipefail

ALLOWLIST=/etc/devcontainer/firewall-allowlist.txt
IPV4='^([0-9]{1,3}\.){3}[0-9]{1,3}$'

if [[ $# -ne 0 ]]; then
    echo "init-firewall.sh takes no arguments; edit .devcontainer/firewall-allowlist.txt and rebuild" >&2
    exit 2
fi

# Start from nothing. Only the filter table is touched: the nat table holds Docker's embedded-DNS rules.
iptables -P INPUT ACCEPT
iptables -P OUTPUT ACCEPT
iptables -P FORWARD DROP
iptables -F
iptables -X
ipset destroy allowed-https 2>/dev/null || true
ipset create allowed-https hash:net

iptables -A INPUT -i lo -j ACCEPT
iptables -A OUTPUT -o lo -j ACCEPT
iptables -A INPUT -m state --state ESTABLISHED,RELATED -j ACCEPT
iptables -A OUTPUT -m state --state ESTABLISHED,RELATED -j ACCEPT

# DNS, only to the resolvers the container is configured with.
for resolver in $(awk '/^nameserver/ { print $2 }' /etc/resolv.conf); do
    if [[ $resolver =~ $IPV4 ]]; then
        iptables -A OUTPUT -p udp -d "$resolver" --dport 53 -j ACCEPT
        iptables -A OUTPUT -p tcp -d "$resolver" --dport 53 -j ACCEPT
    fi
done

host_gateway=$(ip -4 route show default | awk '{ print $3; exit }')

while read -r entry; do
    entry=${entry%%#*}
    entry=${entry//[[:space:]]/}
    [[ -z $entry ]] && continue

    if [[ $entry == *:* ]]; then
        address=${entry%:*}
        port=${entry##*:}
        [[ $address == host-gateway ]] && address=$host_gateway
        if [[ ! $address =~ $IPV4 || ! $port =~ ^[0-9]+$ ]]; then
            echo "firewall: invalid endpoint '$entry'" >&2
            exit 1
        fi
        echo "firewall: allow tcp $address:$port ($entry)"
        iptables -A OUTPUT -p tcp -d "$address" --dport "$port" -j ACCEPT
    else
        # "name/24" allows the /24 network around each address the name resolves to, for CDNs that answer every
        # lookup with another address from the same block.
        name=${entry%/*}
        prefix=32
        if [[ $entry == */* ]]; then
            prefix=${entry##*/}
            if [[ ! $prefix =~ ^(2[4-9]|3[0-2])$ ]]; then
                echo "firewall: invalid prefix in '$entry' (allowed: /24 to /32)" >&2
                exit 1
            fi
        fi
        # Several lookups, to catch rotating answers.
        ips=$(for _ in 1 2 3 4 5; do dig +short +time=3 +tries=2 A "$name"; done | grep -E "$IPV4" | sort -u || true)
        if [[ -z $ips ]]; then
            echo "firewall: could not resolve $name" >&2
            exit 1
        fi
        for ip in $ips; do
            ipset add -exist allowed-https "$ip/$prefix"
        done
        echo "firewall: allow https $name ($(echo $ips), /$prefix)"
    fi
done <"$ALLOWLIST"

iptables -A OUTPUT -p tcp --dport 443 -m set --match-set allowed-https dst -j ACCEPT

# Reject rather than drop, so blocked requests fail at once instead of timing out.
iptables -A OUTPUT -j REJECT --reject-with icmp-admin-prohibited
iptables -P INPUT DROP
iptables -P OUTPUT DROP

# No IPv6 at all.
if ip6tables -L >/dev/null 2>&1; then
    ip6tables -P INPUT DROP
    ip6tables -P OUTPUT DROP
    ip6tables -P FORWARD DROP
    ip6tables -F
    ip6tables -A INPUT -i lo -j ACCEPT
    ip6tables -A OUTPUT -o lo -j ACCEPT
fi

# Check both directions.
if curl -fsS --max-time 5 -o /dev/null https://example.com 2>/dev/null; then
    echo "firewall: FAILED, https://example.com is reachable" >&2
    exit 1
fi
if ! curl -sS --max-time 10 -o /dev/null https://api.anthropic.com; then
    echo "firewall: FAILED, https://api.anthropic.com is not reachable" >&2
    exit 1
fi
echo "firewall: up (example.com blocked, api.anthropic.com reachable)"

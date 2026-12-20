"""Run the StoryForge MCP gateway: ``python -m inference.mcp [--bridge]``."""

from __future__ import annotations

import ipaddress
import sys


def _parse_bridge_args(args: list[str]) -> tuple[str, int] | None:
    host = "127.0.0.1"
    port = 0
    host_seen = False
    port_seen = False
    index = 1
    while index < len(args):
        argument = args[index]
        if argument == "--bridge":
            index += 1
            continue
        if argument in ("--host", "--port"):
            if index + 1 >= len(args):
                raise ValueError(f"{argument} requires a value.")
            value = args[index + 1]
            if argument == "--host":
                if host_seen:
                    raise ValueError("--host can be given only once.")
                host = value.strip()
                host_seen = True
            else:
                if port_seen:
                    raise ValueError("--port can be given only once.")
                try:
                    port = int(value)
                except ValueError:
                    raise ValueError("--port must be an integer.") from None
                if not 0 <= port <= 65535:
                    raise ValueError("--port must be between 0 and 65535.")
                port_seen = True
            index += 2
            continue
        raise ValueError(f"Unknown MCP bridge option '{argument}'.")
    if not host:
        raise ValueError("--host must not be empty.")
    if host.lower().rstrip(".") != "localhost":
        try:
            loopback = ipaddress.ip_address(host).is_loopback
        except ValueError:
            loopback = False
        if not loopback:
            raise ValueError("--host must be a loopback address.")
    return host, port


def main(argv: list[str] | None = None) -> int:
    args = list(sys.argv[1:] if argv is None else argv)
    bridge = bool(args) and args[0] == "--bridge"
    bridge_args: tuple[str, int] | None = None
    if bridge:
        try:
            bridge_args = _parse_bridge_args(args)
        except ValueError as exc:
            print(f"storyforge-mcp: configuration error: {exc}", file=sys.stderr)
            return 2
    elif args:
        print("storyforge-mcp: usage: python -m inference.mcp [--bridge]", file=sys.stderr)
        return 2

    if bridge:
        from .configuration import (
            McpConfigurationError,
            load_bridge_secret,
            load_bridge_settings,
        )

        try:
            load_bridge_settings()
        except McpConfigurationError as exc:
            print(f"storyforge-mcp: configuration error: {exc}", file=sys.stderr)
            return 2
        try:
            load_bridge_secret()
        except McpConfigurationError as exc:
            print(f"storyforge-mcp: configuration error: {exc}", file=sys.stderr)
            return 2
        try:
            from .bridge import run_bridge
        except ModuleNotFoundError:
            print(
                "storyforge-mcp: the MCP SDK is not installed. "
                "Install the optional mcp dependency group.",
                file=sys.stderr,
            )
            return 2
        try:
            assert bridge_args is not None
            run_bridge(host=bridge_args[0], port=bridge_args[1])
        except KeyboardInterrupt:
            return 0
        except Exception:
            print(
                "storyforge-mcp: the bridge stopped with an internal error.",
                file=sys.stderr,
            )
            return 1
        return 0

    try:
        from .configuration import McpConfigurationError, load_settings

        settings = load_settings()
    except McpConfigurationError as exc:
        print(f"storyforge-mcp: configuration error: {exc}", file=sys.stderr)
        return 2
    try:
        from .server import run_stdio
    except ModuleNotFoundError:
        print(
            "storyforge-mcp: the MCP SDK is not installed. "
            "Install the optional mcp dependency group.",
            file=sys.stderr,
        )
        return 2
    import asyncio

    try:
        asyncio.run(run_stdio(settings))
    except KeyboardInterrupt:
        return 0
    except Exception:
        print(
            "storyforge-mcp: the gateway stopped with an internal error.",
            file=sys.stderr,
        )
        return 1
    return 0


if __name__ == "__main__":
    raise SystemExit(main())

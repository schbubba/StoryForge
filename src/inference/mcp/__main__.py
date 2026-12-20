"""Run the StoryForge MCP stdio gateway: ``python -m inference.mcp``."""

from __future__ import annotations

import sys

from .configuration import McpConfigurationError, load_settings


def main() -> int:
    try:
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

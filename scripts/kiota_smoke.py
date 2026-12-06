"""Generate a C# Kiota client from ``openapi.json`` and compile it.

CI runs this on every push and pull request, only after ``openapi.json`` is
confirmed to match the application schema. It requires the .NET SDK and network
access the first time NuGet restores the pinned Kiota tool and client bundle.

    python scripts/kiota_smoke.py

The generated client is kept in a temporary directory, so this never changes
the checked-in OpenAPI document or leaves generated code in the workspace.
"""

from __future__ import annotations

import argparse
import json
import shutil
import subprocess
import sys
import tempfile
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
OPENAPI = ROOT / "openapi.json"
KIOTA_VERSION = "1.39.0"
BUNDLE_VERSION = "2.0.0"

TOOL_MANIFEST = {
    "version": 1,
    "isRoot": True,
    "tools": {
        "microsoft.openapi.kiota": {
            "version": KIOTA_VERSION,
            "commands": ["kiota"],
            "rollForward": False,
        }
    },
}

PROJECT = """\
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net8.0</TargetFramework>
    <ImplicitUsings>enable</ImplicitUsings>
    <Nullable>enable</Nullable>
  </PropertyGroup>
  <ItemGroup>
    <PackageReference Include="Microsoft.Kiota.Bundle" Version="{bundle_version}" />
  </ItemGroup>
</Project>
"""


def _run(command: list[str], *, cwd: Path) -> None:
    print("+ " + " ".join(command), flush=True)
    subprocess.run(command, cwd=cwd, check=True)


def main(argv: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument(
        "--keep",
        action="store_true",
        help="keep the temporary generated client and print its path",
    )
    args = parser.parse_args(argv)

    if shutil.which("dotnet") is None:
        print("dotnet SDK is required for the Kiota smoke test", file=sys.stderr)
        return 2
    if not OPENAPI.is_file():
        print(f"missing checked-in OpenAPI document: {OPENAPI}", file=sys.stderr)
        return 2

    temporary_root = Path(tempfile.mkdtemp(prefix="inference-kiota-"))
    project = temporary_root / "Inference.Client.csproj"
    generated = temporary_root / "client" / "Generated"
    manifest = temporary_root / "dotnet-tools.json"
    try:
        manifest.write_text(json.dumps(TOOL_MANIFEST, indent=2) + "\n", encoding="utf-8")
        project.write_text(
            PROJECT.format(bundle_version=BUNDLE_VERSION), encoding="utf-8"
        )

        _run(
            ["dotnet", "tool", "restore", "--tool-manifest", str(manifest)],
            cwd=temporary_root,
        )
        _run(
            [
                "dotnet",
                "tool",
                "run",
                "kiota",
                "--",
                "generate",
                "-l",
                "CSharp",
                "-d",
                str(OPENAPI),
                "-o",
                str(generated),
                "-n",
                "Inference.Client",
                "-c",
                "ApiClient",
                "--clean-output",
                "--ll",
                "Warning",
            ],
            cwd=temporary_root,
        )
        if not any(generated.rglob("*.cs")):
            # Compiling an empty project would succeed and hide a generator
            # failure, so treat a silent generation as a failed check.
            print(f"Kiota generated no C# sources in {generated}", file=sys.stderr)
            return 1
        _run(
            ["dotnet", "build", str(project), "--nologo", "--verbosity", "minimal"],
            cwd=temporary_root,
        )
    except subprocess.CalledProcessError as exc:
        print(f"Kiota smoke test failed (exit {exc.returncode})", file=sys.stderr)
        if args.keep:
            print(f"temporary files kept at {temporary_root}", file=sys.stderr)
        return exc.returncode or 1
    finally:
        if not args.keep:
            shutil.rmtree(temporary_root, ignore_errors=True)
        elif temporary_root.exists():
            print(f"temporary files kept at {temporary_root}")

    print("Kiota generation and C# compilation succeeded")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())

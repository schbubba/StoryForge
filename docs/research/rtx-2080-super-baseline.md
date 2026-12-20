# Capture RTX 2080 SUPER baseline before testing nvdriver-windows

Status: open hardware investigation. Archived from GitHub issue
[#784](https://github.com/schbubba/StoryForge/issues/784) on 2026-12-20. Needs
access to the Windows test machine with the NVIDIA RTX 2080 SUPER. Complete this
baseline before the separate
[post-install evaluation](rtx-2080-super-nvdriver-evaluation.md).

## Purpose

Establish a reproducible record of the current Windows/NVIDIA driver
configuration and GPU-compute performance **before** attempting to install the
experimental [nvdriver-windows](https://github.com/nvdriver/nvdriver-windows)
project.

This is a hardware investigation, not a commitment to adopt or support the
alternative driver in StoryForge.

## Hardware under test

- GPU: NVIDIA GeForce RTX 2080 SUPER, 8 GB VRAM (Turing)
- Host: Alienware Aurora R10
- CPU: AMD Ryzen 7 3800X
- System memory: 16 GB
- Current known local inference endpoint: LM Studio at
  `http://127.0.0.1:1234/v1` (confirm whether still in use)

Verify all hardware and software details rather than assuming these historical
values are unchanged.

## Baseline capture

Collect and save a dated, reproducible report containing:

### 1. System and driver inventory

- Windows edition, version, build, architecture, and relevant security
  settings.
- NVIDIA driver version, package type, installation date if available.
- GPU name, PCI device identifiers, VBIOS, supported compute capability,
  available VRAM, and current clocks/power/temperature.
- CUDA driver/runtime versions and availability.
- Installed CUDA toolkit, cuDNN, PyTorch, ONNX Runtime, llama.cpp, LM Studio,
  and other relevant GPU software/versions, where present.
- Current Secure Boot and Windows test-signing state.
- Display connection and recovery options; determine whether another usable
  display adapter or recovery path exists.

### 2. Capability baseline

Record which relevant capabilities work today, with evidence:

- CUDA device discovery and a small compute operation.
- PyTorch CUDA availability and a small tensor operation, if installed.
- Existing local inference GPU offload and any available utilization/VRAM
  telemetry.
- llama.cpp or other applicable inference backend availability, if installed.
- NVENC/video encoding capability, if relevant and testable.
- Relevant diagnostics and errors. Distinguish unsupported, not installed, not
  tested, and failed.

### 3. Performance baseline

Run repeatable tests using the same model, prompts, settings, and software
versions that can be used after the driver experiment.

Capture, where applicable:

- Model identity, quantization, context length, generation settings, and GPU
  offload configuration.
- Prompt-processing throughput and generation throughput (tokens/second).
- Time to first token and total run time.
- Peak and steady-state VRAM use, GPU utilization, temperature, clocks, and
  power.
- At least three runs per benchmark where practical; report each result and a
  median.
- Any image-generation benchmark only if an image model and stable test
  configuration are already available.

Do not invent missing measurements or compare unlike workloads.

### 4. Recovery preparation

Document a practical rollback plan before any driver change:

- Identify and obtain the correct official NVIDIA driver installer for this
  exact GPU/Windows version.
- Record how to reach Windows Recovery/Safe Mode if the display driver fails.
- Check BitLocker/device-encryption status and ensure the recovery key is
  safely available to the owner; do not copy secrets into the report.
- Record current Secure Boot/test-signing state and the steps needed to restore
  them.
- Identify any other recovery constraints.

Do not disable security features, uninstall the current driver, or install
nvdriver-windows as part of this baseline task.

## Deliverables

- A dated Markdown report saved under a clearly named output directory, for
  example `out/gpu-driver-evaluation/baseline.md`.
- Machine-readable raw benchmark output where practical.
- Exact commands, tools, versions, test inputs, and configuration needed to
  repeat the measurements.
- A concise go/no-go readiness summary identifying any unresolved recovery
  risks.

## Acceptance criteria

- [ ] Current hardware, Windows, driver, and compute-stack inventory recorded.
- [ ] Existing GPU capabilities classified with evidence.
- [ ] Reproducible performance baseline captured, including individual runs and
  median.
- [ ] Unknown or unavailable measurements explicitly marked; no fabricated
  results.
- [ ] Recovery/rollback plan documented and checked.
- [ ] No driver replacement or security-setting changes performed.
- [ ] Report and raw results saved and summarized.

## Relationship to follow-up

Complete this baseline before attempting the separate post-install evaluation.
The post-install report must use the same workloads and settings wherever
possible so results can be compared fairly.

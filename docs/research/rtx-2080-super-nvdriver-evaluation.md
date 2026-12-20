# Evaluate RTX 2080 SUPER after nvdriver-windows installation

Status: open hardware investigation. Archived from GitHub issue
[#785](https://github.com/schbubba/StoryForge/issues/785) on 2026-12-20. Needs
the Windows test machine and the completed
[baseline](rtx-2080-super-baseline.md). Do not install the experimental driver
unless the baseline report exists, the stock NVIDIA driver recovery path is
documented, and the owner has reviewed the risks.

## Purpose

After the pre-install baseline and recovery plan are complete, evaluate whether
the experimental [nvdriver-windows](https://github.com/nvdriver/nvdriver-windows)
driver provides additional usable GPU capabilities or measurable performance
differences on the NVIDIA RTX 2080 SUPER.

This is an exploratory hardware test. The repository's stated RTX 20-series
support must not be treated as proof of physical-hardware verification. Confirm
the project's current support status and known limitations immediately before
testing.

## Prerequisite

Complete the companion task
[Capture RTX 2080 SUPER baseline before testing nvdriver-windows](rtx-2080-super-baseline.md)
first.

Do not proceed unless the baseline report exists, the stock NVIDIA driver
recovery path is documented, and the owner has reviewed the identified risks.
The machine may be left unusable or without display output if the experimental
driver does not support this GPU.

## Installation record

If the owner elects to proceed, record:

- Exact nvdriver-windows repository URL, release/tag, commit, and downloaded
  artifact hashes where available.
- Installation instructions followed and any deviations.
- Windows version/build and security configuration at installation time.
- Secure Boot and test-signing changes, including prior values and restoration
  instructions.
- Driver/service/device versions and installation logs.
- Any firmware, device initialization, display, CUDA, or compatibility errors.
- Whether Windows boots normally and whether the display remains functional.
- Whether the original NVIDIA driver can be restored using the documented
  rollback procedure.

Do not silently make additional system changes to work around failures. Record
them and stop for owner review when they materially change risk.

## Post-install capability evaluation

Repeat the baseline capability checks, distinguishing:

- Working capabilities.
- Newly available capabilities.
- Capabilities that worked before but regress or stop working.
- Unsupported or unverified capabilities.
- Not-installed and not-tested capabilities.

Check relevant items where supported by the installed driver and available
tools:

- CUDA device discovery and compute operation.
- PyTorch CUDA operation.
- Existing local inference GPU offload.
- llama.cpp or other installed inference backend.
- NVENC/video encoding, if applicable.
- GPU telemetry, memory reporting, and device stability.

Do not claim that a feature is unlocked merely because it appears in a device
listing; verify it with a working operation.

## Performance comparison

Repeat the exact baseline benchmarks using the same:

- Model and model files.
- Quantization, prompt, context length, generation settings, and GPU offload.
- Application/runtime versions, where compatibility permits.
- Benchmark procedure and number of repetitions.

Capture:

- Prompt-processing and generation throughput.
- Time to first token and total run time.
- VRAM use, utilization, temperature, clocks, and power.
- Stability, crashes, visual/display problems, and error logs.

Report individual runs, medians, and percentage differences against baseline.
Explain any differences in software versions or test conditions. Do not
attribute a speed change to the driver if the comparison is not controlled.

## Safety and rollback

- Preserve the pre-install report and original NVIDIA installer.
- Do not leave Secure Boot disabled or test-signing enabled without explicit
  owner approval.
- If the driver fails to initialize, causes instability, or prevents normal
  display/boot, stop testing and follow the documented rollback plan.
- Record whether rollback succeeded and verify the stock NVIDIA driver and
  security settings are restored if rollback is performed.
- Never include passwords, BitLocker recovery keys, API keys, or other secrets
  in reports or logs.

## Deliverables

- A dated Markdown report, for example
  `out/gpu-driver-evaluation/post-install.md`.
- Raw benchmark results and relevant sanitized logs.
- A side-by-side comparison against the baseline.
- A capability matrix identifying verified gains, regressions, unchanged
  behavior, and unknowns.
- A final recommendation: retain for further experimentation, roll back, or
  inconclusive.

## Acceptance criteria

- [ ] Prerequisite baseline report reviewed before installation.
- [ ] Exact driver build and installation procedure recorded.
- [ ] Boot, display, device initialization, and security-setting outcomes
  recorded.
- [ ] Relevant GPU capabilities tested with actual operations and evidence.
- [ ] Same baseline workloads repeated where possible.
- [ ] Performance differences calculated and limitations explained.
- [ ] Stability and compatibility regressions documented.
- [ ] Rollback outcome and final security state recorded.
- [ ] Post-install report and raw results saved and summarized.

## Scope boundary

This investigation does not authorize changes to StoryForge provider
contracts, runtime architecture, supported hardware claims, or production
installation requirements. Any product-level implications should be proposed
separately after the evidence is reviewed.

namespace StoryForge.App.Web;

/// <summary>
/// The review page is embedded so a published binary has no content-root or
/// static-file pipeline to misconfigure. It uses no external scripts, fonts or
/// styles, and it only speaks to this host's JSON endpoints.
/// </summary>
internal static class WebAssets
{
    public const string Html = """
<!doctype html>
<html lang="en">
<head>
  <meta charset="utf-8">
  <meta name="viewport" content="width=device-width, initial-scale=1">
  <title>StoryForge Review</title>
  <link rel="stylesheet" href="/app.css">
</head>
<body>
  <header class="topbar">
    <div>
      <h1>StoryForge</h1>
      <p class="muted">Local project and production review</p>
    </div>
    <span id="health" class="pill">connecting…</span>
  </header>

  <main class="layout">
    <aside class="panel projects">
      <div class="panel-title">
        <h2>Projects</h2>
        <button id="refresh-projects" class="secondary" type="button">Refresh</button>
      </div>
      <ul id="project-list" class="list"></ul>
    </aside>

    <section id="workspace" class="workspace">
      <div id="empty" class="empty">Select a project to inspect its production.</div>
      <div id="project-view" hidden>
        <div class="panel-title">
          <div>
            <h2 id="project-title"></h2>
            <p id="project-meta" class="muted"></p>
          </div>
        </div>

        <div class="tabs" role="tablist">
          <button class="tab active" data-tab="artifacts" type="button">Artifacts</button>
          <button class="tab" data-tab="jobs" type="button">Jobs</button>
          <button class="tab" data-tab="qa" type="button">QA reports</button>
        </div>

        <section id="tab-artifacts" class="tab-panel">
          <div class="split">
            <div class="panel">
              <h3>Versions</h3>
              <table class="table">
                <thead><tr><th>Artifact</th><th>Type</th><th>Episode</th><th>Ver</th><th>Status</th></tr></thead>
                <tbody id="artifact-rows"></tbody>
              </table>
            </div>

            <div class="panel">
              <div class="panel-title">
                <h3 id="artifact-heading">Select a version</h3>
                <span id="artifact-status" class="pill"></span>
              </div>

              <div id="artifact-empty" class="empty small">Choose a version to inspect its content, diff and QA evidence.</div>
              <div id="artifact-view" hidden>
                <div class="controls">
                  <label>Version
                    <select id="version-select"></select>
                  </label>
                  <button id="load-version" class="secondary" type="button">Load</button>
                </div>

                <div id="content-error" class="notice error" hidden></div>
                <pre id="artifact-content" class="content"></pre>

                <div class="panel inset">
                  <h3>QA evidence</h3>
                  <div id="qa-evidence" class="muted">No QA report for this version.</div>
                </div>

                <div class="panel inset">
                  <h3>Compare versions</h3>
                  <div class="controls">
                    <label>From <select id="diff-from"></select></label>
                    <label>To <select id="diff-to"></select></label>
                    <button id="diff-button" class="secondary" type="button">Show diff</button>
                  </div>
                  <div id="diff-summary" class="muted"></div>
                  <div id="diff-output" class="diff"></div>
                </div>

                <div class="panel inset">
                  <h3>Review decision</h3>
                  <div class="controls">
                    <label>Reviewer <input id="reviewer" value="local-reviewer" maxlength="100"></label>
                    <label>Notes <input id="review-notes" maxlength="500"></label>
                    <button id="approve" class="primary" type="button">Approve</button>
                    <button id="reject" class="danger" type="button">Reject</button>
                  </div>
                  <div id="review-result" class="muted"></div>
                </div>
              </div>
            </div>
          </div>
        </section>

        <section id="tab-jobs" class="tab-panel" hidden>
          <div class="panel">
            <h3>Production jobs</h3>
            <table class="table">
              <thead><tr><th>Job</th><th>Episode</th><th>Status</th><th>Stage</th><th>Progress</th><th>Error</th></tr></thead>
              <tbody id="job-rows"></tbody>
            </table>
          </div>
        </section>

        <section id="tab-qa" class="tab-panel" hidden>
          <div class="panel">
            <h3>QA reports</h3>
            <table class="table">
              <thead><tr><th>Report</th><th>Artifact</th><th>Type</th><th>Passed</th><th>Errors</th><th>Warnings</th><th>Judge</th></tr></thead>
              <tbody id="qa-rows"></tbody>
            </table>
          </div>
        </section>
      </div>
    </section>
  </main>

  <script src="/app.js"></script>
</body>
</html>
""";

    public const string Css = """
:root {
  color-scheme: dark;
  --bg: #11151b;
  --panel: #181e26;
  --panel-2: #1f2732;
  --line: #2c3745;
  --text: #e8edf4;
  --muted: #93a1b3;
  --accent: #7cc4ff;
  --green: #6bd6a4;
  --red: #ff8b8b;
  --amber: #ffd479;
}
* { box-sizing: border-box; }
html, body { margin: 0; min-height: 100%; background: var(--bg); color: var(--text); }
body { font: 14px/1.5 ui-sans-serif, system-ui, -apple-system, "Segoe UI", sans-serif; }
h1, h2, h3 { margin: 0; font-weight: 650; letter-spacing: -0.01em; }
h1 { font-size: 20px; }
h2 { font-size: 18px; }
h3 { font-size: 14px; color: var(--muted); text-transform: uppercase; letter-spacing: 0.08em; }
p { margin: 2px 0 0; }
button, input, select {
  font: inherit;
  color: var(--text);
  background: var(--panel-2);
  border: 1px solid var(--line);
  border-radius: 7px;
  padding: 7px 10px;
}
button { cursor: pointer; }
button:hover { border-color: var(--accent); }
button.primary { background: #1d4f74; border-color: #2f79aa; }
button.secondary { background: transparent; }
button.danger { background: #4a2025; border-color: #7a333b; }
button:disabled { opacity: 0.5; cursor: default; }
input { min-width: 140px; }
.topbar {
  display: flex; align-items: center; justify-content: space-between;
  padding: 16px 22px; border-bottom: 1px solid var(--line); background: #0d1116;
}
.layout { display: grid; grid-template-columns: 280px minmax(0, 1fr); gap: 16px; padding: 16px; }
.panel { background: var(--panel); border: 1px solid var(--line); border-radius: 10px; padding: 14px; }
.panel.inset { background: #141a21; margin-top: 12px; }
.panel-title { display: flex; align-items: flex-start; justify-content: space-between; gap: 12px; }
.projects { min-height: 240px; }
.list { list-style: none; margin: 12px 0 0; padding: 0; display: grid; gap: 6px; }
.list button {
  width: 100%; text-align: left; background: transparent; border-color: transparent; padding: 9px;
}
.list button:hover, .list button.active { background: var(--panel-2); border-color: var(--line); }
.muted { color: var(--muted); }
.small { font-size: 13px; }
.pill {
  display: inline-block; border: 1px solid var(--line); border-radius: 999px;
  padding: 2px 9px; font-size: 12px; color: var(--muted); background: #131920;
}
.pill.good { color: var(--green); border-color: #2d6e54; }
.pill.bad { color: var(--red); border-color: #743c43; }
.pill.warn { color: var(--amber); border-color: #71603a; }
.workspace { min-width: 0; }
.empty { padding: 40px 16px; text-align: center; color: var(--muted); }
.empty.small { padding: 20px 8px; }
.tabs { display: flex; gap: 4px; margin: 14px 0 10px; border-bottom: 1px solid var(--line); }
.tab { border: 0; border-bottom: 2px solid transparent; border-radius: 0; background: transparent; color: var(--muted); }
.tab.active { color: var(--text); border-bottom-color: var(--accent); }
.split { display: grid; grid-template-columns: minmax(260px, 0.9fr) minmax(0, 1.4fr); gap: 12px; }
.table { width: 100%; border-collapse: collapse; margin-top: 10px; }
.table th, .table td { text-align: left; padding: 7px 8px; border-bottom: 1px solid var(--line); vertical-align: top; }
.table th { color: var(--muted); font-weight: 550; font-size: 12px; text-transform: uppercase; letter-spacing: 0.05em; }
.table tbody tr { cursor: pointer; }
.table tbody tr:hover, .table tbody tr.active { background: var(--panel-2); }
.controls { display: flex; flex-wrap: wrap; gap: 10px; align-items: end; margin: 10px 0; }
.controls label { display: grid; gap: 3px; color: var(--muted); font-size: 12px; }
.content {
  white-space: pre-wrap; overflow-wrap: anywhere; background: #0e1319; border: 1px solid var(--line);
  border-radius: 8px; padding: 12px; max-height: 340px; overflow: auto;
  font: 13px/1.55 ui-monospace, SFMono-Regular, Consolas, monospace;
}
.diff { margin-top: 8px; max-height: 320px; overflow: auto; font: 12px/1.5 ui-monospace, Consolas, monospace; }
.diff div { white-space: pre-wrap; padding: 1px 6px; }
.diff .added { background: #123326; color: #a8ecc9; }
.diff .removed { background: #3a1c21; color: #ffc0c4; }
.diff .context { color: var(--muted); }
.diff .field { padding: 3px 6px; border-bottom: 1px solid var(--line); }
.notice { padding: 9px 10px; border-radius: 7px; margin: 8px 0; }
.notice.error { background: #3a1c21; color: #ffc0c4; }
.qa-line { margin: 4px 0; }
.qa-finding { margin: 6px 0; padding-left: 9px; border-left: 2px solid var(--line); }
@media (max-width: 900px) {
  .layout { grid-template-columns: 1fr; }
  .split { grid-template-columns: 1fr; }
}
""";

    public const string JavaScript = """
const state = {
  projects: [],
  detail: null,
  projectId: null,
  artifactId: null,
  version: null,
};

const $ = (id) => document.getElementById(id);

async function api(path, options) {
  const response = await fetch(path, {
    headers: { "Content-Type": "application/json" },
    ...options,
  });
  const text = await response.text();
  let body = null;
  if (text) {
    try { body = JSON.parse(text); } catch { body = { error: text }; }
  }
  if (!response.ok) {
    throw new Error((body && body.error) || `${response.status} ${response.statusText}`);
  }
  return body;
}

function elem(tag, text, className) {
  const node = document.createElement(tag);
  if (text !== undefined && text !== null) node.textContent = String(text);
  if (className) node.className = className;
  return node;
}

function statusPill(status) {
  const pill = elem("span", status, "pill");
  if (status === "approved") pill.classList.add("good");
  else if (status === "rejected") pill.classList.add("bad");
  else if (status === "superseded") pill.classList.add("warn");
  return pill;
}

async function refreshHealth() {
  try {
    await api("/api/health");
    $("health").textContent = "local · read/write";
    $("health").className = "pill good";
  } catch {
    $("health").textContent = "offline";
    $("health").className = "pill bad";
  }
}

async function loadProjects() {
  state.projects = await api("/api/projects");
  const list = $("project-list");
  list.replaceChildren();
  if (state.projects.length === 0) {
    list.append(elem("li", "No projects yet. Create one with the CLI.", "muted"));
    return;
  }
  for (const project of state.projects) {
    const item = document.createElement("li");
    const button = elem("button", project.title);
    button.addEventListener("click", () => selectProject(project.id));
    if (project.id === state.projectId) button.classList.add("active");
    item.append(button, elem("div", project.id, "muted small"));
    list.append(item);
  }
}

async function selectProject(projectId) {
  state.projectId = projectId;
  state.artifactId = null;
  state.version = null;
  state.detail = await api(`/api/projects/${encodeURIComponent(projectId)}`);
  await loadProjects();

  $("empty").hidden = true;
  $("project-view").hidden = false;
  $("project-title").textContent = state.detail.project.title;
  $("project-meta").textContent =
    `${state.detail.project.id} · schema ${state.detail.project.schemaVersion} · ` +
    `${state.detail.episodes.length} episodes · ${state.detail.artifacts.length} versions`;

  renderArtifacts();
  renderJobs();
  renderQa();
  showArtifactEmpty();
}

function showArtifactEmpty() {
  $("artifact-empty").hidden = false;
  $("artifact-view").hidden = true;
}

function renderArtifacts() {
  const rows = $("artifact-rows");
  rows.replaceChildren();
  const artifacts = state.detail.artifacts;
  if (artifacts.length === 0) {
    const row = document.createElement("tr");
    row.append(elem("td", "No artifact versions recorded.", "muted"));
    row.firstChild.colSpan = 5;
    rows.append(row);
    return;
  }

  for (const artifact of artifacts) {
    const row = document.createElement("tr");
    if (artifact.artifactId === state.artifactId && artifact.version === state.version) {
      row.classList.add("active");
    }
    row.append(
      elem("td", artifact.artifactId),
      elem("td", artifact.type),
      elem("td", artifact.episodeId || "—"),
      elem("td", artifact.version),
      document.createElement("td"),
    );
    row.lastChild.append(statusPill(artifact.status));
    row.addEventListener("click", () => {
      state.artifactId = artifact.artifactId;
      state.version = artifact.version;
      renderArtifacts();
      loadVersion(artifact.version);
    });
    rows.append(row);
  }
}

function versionsFor(artifactId) {
  return state.detail.artifacts
    .filter((artifact) => artifact.artifactId === artifactId)
    .map((artifact) => artifact.version)
    .sort((left, right) => left - right);
}

function fillVersions(select, versions, selected) {
  select.replaceChildren();
  for (const version of versions) {
    const option = document.createElement("option");
    option.value = String(version);
    option.textContent = String(version);
    if (version === selected) option.selected = true;
    select.append(option);
  }
}

async function loadVersion(version) {
  const artifactId = state.artifactId;
  if (!artifactId) return;
  const versions = versionsFor(artifactId);
  state.version = version;
  $("artifact-empty").hidden = true;
  $("artifact-view").hidden = false;
  $("artifact-heading").textContent = `${artifactId} v${version}`;
  $("review-result").textContent = "";
  $("diff-summary").textContent = "";
  $("diff-output").replaceChildren();
  $("content-error").hidden = true;

  const current = state.detail.artifacts.find(
    (item) => item.artifactId === artifactId && item.version === version);
  const status = $("artifact-status");
  status.textContent = current ? current.status : "";
  status.className = "pill";

  fillVersions($("version-select"), versions, version);
  fillVersions($("diff-from"), versions, versions.length > 1 ? versions[versions.length - 2] : version);
  fillVersions($("diff-to"), versions, version);

  try {
    const content = await api(
      `/api/projects/${encodeURIComponent(state.projectId)}/artifacts/` +
      `${encodeURIComponent(artifactId)}/${version}`);
    $("artifact-content").textContent = content.text || "";
    if (content.contentError) {
      $("content-error").hidden = false;
      $("content-error").textContent = content.contentError;
      $("artifact-content").textContent = content.text || "";
    }
    renderQaEvidence(content.qa);
  } catch (error) {
    $("artifact-content").textContent = "";
    $("content-error").hidden = false;
    $("content-error").textContent = error.message;
    renderQaEvidence(null);
  }
}

function renderQaEvidence(qa) {
  const box = $("qa-evidence");
  box.replaceChildren();
  if (!qa) {
    box.textContent = "No QA report for this version.";
    box.className = "muted";
    return;
  }
  box.className = "";
  box.append(
    elem("div", `${qa.passed ? "Passed" : "Failed"} · ${qa.errors} errors · ${qa.warnings} warnings`, "qa-line"),
    elem("div", `${qa.wordCount} words${qa.targetWordCount ? ` (target ${qa.targetWordCount})` : ""}`, "qa-line"),
  );
  for (const finding of qa.findings) {
    const item = elem("div", null, "qa-finding");
    item.append(
      elem("strong", `${finding.severity}: ${finding.code}`),
      elem("div", finding.message, "muted"),
    );
    if (finding.evidence) item.append(elem("div", finding.evidence, "small"));
    box.append(item);
  }
  if (qa.judgment) {
    const judgment = elem("div", null, "qa-finding");
    judgment.append(
      elem("strong", `Judge ${qa.judgment.score.toFixed(2)} · ${qa.judgment.modelId}`),
      elem("div", qa.judgment.summary, "muted"),
    );
    for (const dimension of qa.judgment.dimensions) {
      judgment.append(elem("div", `${dimension.name}: ${dimension.score} — ${dimension.evidence}`, "small"));
    }
    box.append(judgment);
  }
}

async function showDiff() {
  const artifactId = state.artifactId;
  if (!artifactId) return;
  const from = Number($("diff-from").value);
  const to = Number($("diff-to").value);
  $("diff-summary").textContent = "Loading…";
  $("diff-output").replaceChildren();
  try {
    const diff = await api(
      `/api/projects/${encodeURIComponent(state.projectId)}/diff?` +
      `artifact=${encodeURIComponent(artifactId)}&from=${from}&to=${to}`);
    $("diff-summary").textContent = diff.format === "structured"
      ? `Structured: +${diff.added} -${diff.removed} ~${diff.changed} =${diff.unchanged}`
      : `Text: +${diff.added} -${diff.removed}`;
    for (const line of diff.lines) {
      $("diff-output").append(elem("div", line.text, line.kind));
    }
    for (const field of diff.fields) {
      const text = field.kind === "added"
        ? `+ ${field.path} = ${field.newValue}`
        : field.kind === "removed"
          ? `- ${field.path} = ${field.oldValue}`
          : `~ ${field.path}: ${field.oldValue} → ${field.newValue}`;
      $("diff-output").append(elem("div", text, `field ${field.kind === "added" ? "added" : field.kind === "removed" ? "removed" : ""}`));
    }
  } catch (error) {
    $("diff-summary").textContent = error.message;
  }
}

async function review(decision) {
  if (!state.artifactId || !state.version) return;
  const reviewer = $("reviewer").value.trim();
  if (!reviewer) {
    $("review-result").textContent = "Reviewer is required.";
    return;
  }
  $("review-result").textContent = "Saving…";
  try {
    await api(
      `/api/projects/${encodeURIComponent(state.projectId)}/artifacts/` +
      `${encodeURIComponent(state.artifactId)}/${state.version}/review`,
      {
        method: "POST",
        body: JSON.stringify({
          decision,
          reviewer,
          notes: $("review-notes").value.trim() || null,
        }),
      });
    $("review-result").textContent = `Recorded ${decision}.`;
    state.detail = await api(`/api/projects/${encodeURIComponent(state.projectId)}`);
    renderArtifacts();
    await loadVersion(state.version);
    $("review-result").textContent = `Recorded ${decision}.`;
  } catch (error) {
    $("review-result").textContent = error.message;
  }
}

function renderJobs() {
  const rows = $("job-rows");
  rows.replaceChildren();
  if (state.detail.jobs.length === 0) {
    const row = document.createElement("tr");
    const cell = elem("td", "No jobs recorded.", "muted");
    cell.colSpan = 6;
    row.append(cell);
    rows.append(row);
    return;
  }
  for (const job of state.detail.jobs) {
    const row = document.createElement("tr");
    row.append(
      elem("td", job.id),
      elem("td", job.episodeId || "—"),
      elem("td", job.status),
      elem("td", job.currentStage || "—"),
      elem("td", `${job.progress}%`),
      elem("td", job.error || "—"),
    );
    rows.append(row);
  }
}

function renderQa() {
  const rows = $("qa-rows");
  rows.replaceChildren();
  if (state.detail.qa.length === 0) {
    const row = document.createElement("tr");
    const cell = elem("td", "No QA reports recorded.", "muted");
    cell.colSpan = 7;
    row.append(cell);
    rows.append(row);
    return;
  }
  for (const report of state.detail.qa) {
    const row = document.createElement("tr");
    row.append(
      elem("td", report.reportId),
      elem("td", report.artifactId),
      elem("td", report.artifactType),
      elem("td", report.passed ? "yes" : "no"),
      elem("td", report.errors),
      elem("td", report.warnings),
      elem("td", report.judgeScore === null || report.judgeScore === undefined
        ? "—" : report.judgeScore.toFixed(2)),
    );
    rows.append(row);
  }
}

document.querySelectorAll(".tab").forEach((tab) => {
  tab.addEventListener("click", () => {
    document.querySelectorAll(".tab").forEach((item) => item.classList.remove("active"));
    tab.classList.add("active");
    for (const name of ["artifacts", "jobs", "qa"]) {
      $(`tab-${name}`).hidden = name !== tab.dataset.tab;
    }
  });
});

$("refresh-projects").addEventListener("click", () => loadProjects().catch(showFatal));
$("load-version").addEventListener("click", () => loadVersion(Number($("version-select").value)));
$("diff-button").addEventListener("click", () => showDiff());
$("approve").addEventListener("click", () => review("approved"));
$("reject").addEventListener("click", () => review("rejected"));

function showFatal(error) {
  $("health").textContent = error.message;
  $("health").className = "pill bad";
}

refreshHealth();
loadProjects().catch(showFatal);
""";
}

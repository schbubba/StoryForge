using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using InferencePlatform.Client;
using InferencePlatform.Contracts;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using StoryForge.App.Storage;
using StoryForge.App.Storage.Projects;
using StoryForge.App.Web;
using StoryForge.ShortDrama.Context;
using StoryForge.ShortDrama.Drafts;
using StoryForge.ShortDrama.Episodes;
using StoryForge.ShortDrama.Exports;
using StoryForge.ShortDrama.Jobs;
using StoryForge.ShortDrama.Qa;
using StoryForge.ShortDrama.Revisions;
using StoryForge.ShortDrama.Sfx;
using StoryForge.ShortDrama.Story;
using StoryForge.ShortDrama.Tools;
using StoryForge.ShortDrama.Voice;

namespace StoryForge.App;

/// <summary>
/// Console composition root. Host services are built here; the commands
/// themselves live in <see cref="DraftCommand"/>, <see cref="DoctorCommand"/>,
/// <see cref="ValidateCommand"/>, <see cref="CompareCommand"/>,
/// <see cref="ArtifactGraphCommand"/>, <see cref="ProjectCommand"/>,
/// <see cref="ProjectHierarchyCommand"/>, <see cref="ProjectCharacterCommand"/>,
/// <see cref="ProjectLocationCommand"/> and <see cref="ProjectCanonCommand"/>.
/// </summary>
public static class Application
{
    private const string Usage =
        "StoryForge\n"
        + "\n"
        + "Usage:\n"
        + "  StoryForge.App draft --brief <path> [--provider <id>] [--model <id>] [--drafts <dir>]\n"
        + "  StoryForge.App draft --brief <path> --project <slug> [--episode <slug>]\n"
        + "      [--projects <dir>] [--provider <id>] [--model <id>]\n"
        + "  StoryForge.App episode outline --brief <path> [--project <slug> [--episode <slug>]]\n"
        + "      [--drafts <dir>] [--provider <id>] [--model <id>]\n"
        + "  StoryForge.App episode show --id <outline-id> [--drafts <dir>] [--project <slug>]\n"
        + "  StoryForge.App episode approve --id <outline-id> [--approver <name>] [--notes <text>]\n"
        + "      [--drafts <dir>] [--project <slug>]\n"
        + "  StoryForge.App episode reject --id <outline-id> [--approver <name>] [--notes <text>]\n"
        + "      [--drafts <dir>] [--project <slug>]\n"
        + "  StoryForge.App episode plan --id <outline-id> [--drafts <dir>] [--project <slug>]\n"
        + "  StoryForge.App episode generate --id <outline-id> [--scene <scene-id>]\n"
        + "      [--drafts <dir>] [--project <slug>] [--provider <id>] [--model <id>]\n"
        + "  StoryForge.App episode assemble --id <outline-id> [--drafts <dir>] [--project <slug>]\n"
        + "      [--out <file.mp4>] [--episode <slug>] [--fps <n>] [--loudness <lufs>]\n"
        + "  StoryForge.App doctor [--brief <path>] [--smoke] [--provider <id>] [--model <id>]\n"
        + "  StoryForge.App validate --project <slug> [--projects <dir>]\n"
        + "  StoryForge.App validate --brief <path> [--project <slug> [--episode <slug>]\n"
        + "      [--projects <dir>]]\n"
        + "  StoryForge.App compare [--drafts <dir>]\n"
        + "  StoryForge.App diff --project <slug> --artifact <artifact-id>\n"
        + "      --from <n> --to <n> [--projects <dir>]\n"
        + "  StoryForge.App rate --id <id> --score <1-5> [--notes <text>] [--drafts <dir>]\n"
        + "  StoryForge.App qa report --id <id> [--scene <scene-id>]\n"
        + "      [--drafts <dir> | --project <slug>]\n"
        + "  StoryForge.App qa list --id <id> [--drafts <dir> | --project <slug>]\n"
        + "  StoryForge.App qa judge --id <id> [--scene <scene-id>]\n"
        + "      [--provider <id>] [--model <id>] [--drafts <dir> | --project <slug>]\n"
        + "  StoryForge.App qa rate --id <id> --score <1-5> [--notes <text>] [--scene <scene-id>]\n"
        + "      [--drafts <dir> | --project <slug>]\n"
        + "  StoryForge.App qa calibrate [--min-samples <n>]\n"
        + "      [--drafts <dir> | --project <slug>]\n"
        + "  StoryForge.App qa review --id <id> --decision <approve|reject|revision>\n"
        + "      --reviewer <name> [--notes <text>] [--scene <scene-id>]\n"
        + "      [--drafts <dir> | --project <slug>]\n"
        + "  StoryForge.App qa status --id <id> [--scene <scene-id>]\n"
        + "      [--drafts <dir> | --project <slug>]\n"
        + "  StoryForge.App qa gate --id <id> [--scene <scene-id>]\n"
        + "      [--drafts <dir> | --project <slug>]\n"
        + "  StoryForge.App qa continuity --project <slug> --id <id> [--scene <scene-id>]\n"
        + "      [--ai] [--provider <id>] [--model <id>]\n"
        + "  StoryForge.App workflow list [--workflows <dir>]\n"
        + "  StoryForge.App workflow validate [--workflows <dir>]\n"
        + "  StoryForge.App workflow types\n"
        + "  StoryForge.App tool list\n"
        + "  StoryForge.App tool run --project <slug> --artifact <artifact-id> --version <n>\n"
        + "      [--tool <id>] [--projects <dir>]\n"
        + "  StoryForge.App revision request --project <slug> --artifact <artifact-id>\n"
        + "      --version <n> --instruction <text> --author <name> --reason <text>\n"
        + "      [--provider <id>] [--model <id>] [--projects <dir>]\n"
        + "  StoryForge.App revision list --project <slug> [--projects <dir>]\n"
        + "  StoryForge.App revision show --project <slug> --id <revision-id> [--projects <dir>]\n"
        + "  StoryForge.App revision accept --project <slug> --id <revision-id>\n"
        + "      --reviewer <name> [--notes <text>] [--projects <dir>]\n"
        + "  StoryForge.App revision reject --project <slug> --id <revision-id>\n"
        + "      --reviewer <name> --notes <text> [--projects <dir>]\n"
        + "  StoryForge.App revision rollback --project <slug> --id <revision-id>\n"
        + "      --reviewer <name> [--notes <text>] [--projects <dir>]\n"
        + "  StoryForge.App revision repair --project <slug> [--discard-pending]\n"
        + "      [--projects <dir>]\n"
        + "  StoryForge.App job start --project <slug> [--episode <slug>] --brief <path>\n"
        + "      [--provider <id>] [--model <id>] [--projects <dir>]\n"
        + "  StoryForge.App job list --project <slug> [--projects <dir>]\n"
        + "  StoryForge.App job status --project <slug> --id <job-id> [--projects <dir>]\n"
        + "  StoryForge.App job cancel --project <slug> --id <job-id> [--projects <dir>]\n"
        + "  StoryForge.App job resume --project <slug> --id <job-id>\n"
        + "      [--provider <id>] [--model <id>] [--projects <dir>]\n"
        + "  StoryForge.App batch start --project <slug> --manifest <path>\n"
        + "      [--concurrency <n>] [--qa-sample <plan>] [--sample-seed <n>]\n"
        + "      [--provider <id>] [--model <id>] [--projects <dir>]\n"
        + "  StoryForge.App batch status --project <slug> --id <batch-id> [--projects <dir>]\n"
        + "  StoryForge.App batch resume --project <slug> --id <batch-id>\n"
        + "      [--provider <id>] [--model <id>] [--projects <dir>]\n"
        + "  StoryForge.App batch list --project <slug> [--projects <dir>]\n"
        + "  StoryForge.App export episode --project <slug> --episode <slug> --out <path>\n"
        + "      [--profile <name>] [--projects <dir>]\n"
        + "  StoryForge.App export season --project <slug> --season <slug> --out <path>\n"
        + "      [--profile <name>] [--projects <dir>]\n"
        + "  StoryForge.App export settings --project <slug> [--projects <dir>]\n"
        + "  StoryForge.App export credits --project <slug> --credit '<role>=<name>'\n"
        + "      [--credit '<role>=<name>' ...] [--rolling] [--projects <dir>]\n"
        + "  StoryForge.App export profile --project <slug> --name <slug>\n"
        + "      [--format markdown|fountain] [--platform <name>] [--marker <text>]\n"
        + "      [--no-credits] [--projects <dir>]\n"
        + "  StoryForge.App web [--projects <dir>] [--workflows <dir>] [--port <n>]\n"
        + "  StoryForge.App voice cast set --project <slug> --character <id>\n"
        + "      --engine <id> --voice <id> [--rate <n>] [--pitch <n>] [--loudness <n>]\n"
        + "      [--projects <dir>]\n"
        + "  StoryForge.App voice cast show --project <slug> [--projects <dir>]\n"
        + "  StoryForge.App voice lexicon set --project <slug> --term <text>\n"
        + "      --replacement <text> [--projects <dir>]\n"
        + "  StoryForge.App voice lexicon show --project <slug> [--projects <dir>]\n"
        + "  StoryForge.App voice render --project <slug> --outline <id>\n"
        + "      (--line <line-id> | --all) [--episode <slug>] [--projects <dir>]\n"
        + "  StoryForge.App music plan --project <slug> --outline <id>\n"
        + "      [--projects <dir>]\n"
        + "  StoryForge.App music cues --project <slug> --outline <id> [--projects <dir>]\n"
        + "  StoryForge.App music render --project <slug> --outline <id>\n"
        + "      (--cue <cue-id> | --all) [--engine <id>] [--episode <slug>]\n"
        + "      [--projects <dir>]\n"
        + "  StoryForge.App sfx add --project <slug> --id <effect> --source <text>\n"
        + "      --licence <text> --path <relative> [--attribution <text>]\n"
        + "      [--tags <a,b>] [--duration <sec>] [--projects <dir>]\n"
        + "  StoryForge.App sfx list --project <slug> [--projects <dir>]\n"
        + "  StoryForge.App sfx validate --project <slug>\n"
        + "      [--profile personal|commercial] [--projects <dir>]\n"
        + "  StoryForge.App sfx plan --project <slug> --outline <id>\n"
        + "      [--projects <dir>]\n"
        + "  StoryForge.App sfx render --project <slug> --outline <id>\n"
        + "      (--cue <cue-id> | --all) [--profile personal|commercial]\n"
        + "      [--generate-missing <engine>] [--episode <slug>] [--projects <dir>]\n"
        + "  StoryForge.App sfx credits --project <slug> --outline <id>\n"
        + "      [--projects <dir>]\n"
        + "  StoryForge.App graph --project <slug> [--artifact <artifact-id>\n"
        + "      [--version <n>] [--trace | --inputs]] [--projects <dir>]\n"
        + "  StoryForge.App project create --id <slug> --title <title> [--projects <dir>]\n"
        + "  StoryForge.App project open --id <slug> [--projects <dir>]\n"
        + "  StoryForge.App project list [--projects <dir>]\n"
        + "  StoryForge.App project show --id <slug> [--projects <dir>]\n"
        + "  StoryForge.App project series create --project <slug> --id <slug> --title <title>\n"
        + "      [--projects <dir>]\n"
        + "  StoryForge.App project season create --project <slug> --series <slug> --id <slug>\n"
        + "      --title <title> [--projects <dir>]\n"
        + "  StoryForge.App project episode create --project <slug> --id <slug> --title <title>\n"
        + "      [--series <slug>] [--season <slug>] [--projects <dir>]\n"
        + "  StoryForge.App project tree --project <slug> [--projects <dir>]\n"
        + "  StoryForge.App project series move --project <slug> --id <slug>\n"
        + "      (--before <slug> | --after <slug>) [--projects <dir>]\n"
        + "  StoryForge.App project season move --project <slug> --series <slug> --id <slug>\n"
        + "      (--before <slug> | --after <slug>) [--projects <dir>]\n"
        + "  StoryForge.App project episode move --project <slug> --id <slug>\n"
        + "      (--before <slug> | --after <slug>) [--projects <dir>]\n"
        + "  StoryForge.App project import --id <slug> --drafts <dir> --dry-run [--projects <dir>]\n"
        + "  StoryForge.App project graph backfill --project <slug> [--dry-run] [--projects <dir>]\n"
        + "  StoryForge.App project character create --project <slug> --id <slug> --name <name>\n"
        + "      [--appearance <text>] [--voice <text>] [--personality <text>]\n"
        + "      [--background <text>] [--motivation <text>]... [--knowledge <text>]...\n"
        + "      [--projects <dir>]\n"
        + "  StoryForge.App project character list --project <slug> [--projects <dir>]\n"
        + "  StoryForge.App project character show --project <slug> --id <slug>\n"
        + "      [--episode <slug>] [--scene <n>] [--projects <dir>]\n"
        + "  StoryForge.App project character update --project <slug> --id <slug>\n"
        + "      [--name <name>] [--appearance <text>] [--voice <text>] [--personality <text>]\n"
        + "      [--background <text>] [--motivation <text>]... [--knowledge <text>]...\n"
        + "      [--projects <dir>]\n"
        + "  StoryForge.App project character delete --project <slug> --id <slug> [--projects <dir>]\n"
        + "  StoryForge.App project character relate --project <slug> --id <slug> --target <slug>\n"
        + "      --kind <kind> [--description <text>] [--projects <dir>]\n"
        + "  StoryForge.App project character unrelate --project <slug> --id <slug> --target <slug>\n"
        + "      --kind <kind> [--projects <dir>]\n"
        + "  StoryForge.App project character state set --project <slug> --id <slug>\n"
        + "      --episode <slug> [--scene <n>] [--clothing <text>]... [--injury <text>]...\n"
        + "      [--learned <text>]... [--projects <dir>]\n"
        + "  StoryForge.App project character state clear --project <slug> --id <slug>\n"
        + "      --episode <slug> [--scene <n>] [--projects <dir>]\n"
        + "  StoryForge.App project location create --project <slug> --id <slug> --name <name>\n"
        + "      [--description <text>] [--layout <text>] [--atmosphere <text>]\n"
        + "      [--prop <text>]... [--condition <text>]... [--character <slug>]...\n"
        + "      [--projects <dir>]\n"
        + "  StoryForge.App project location list --project <slug> [--projects <dir>]\n"
        + "  StoryForge.App project location show --project <slug> --id <slug>\n"
        + "      [--projects <dir>]\n"
        + "  StoryForge.App project location update --project <slug> --id <slug>\n"
        + "      [--name <name>] [--description <text>] [--layout <text>]\n"
        + "      [--atmosphere <text>] [--prop <text>]... [--condition <text>]...\n"
        + "      [--character <slug>]... [--projects <dir>]\n"
        + "  StoryForge.App project location delete --project <slug> --id <slug>\n"
        + "      [--projects <dir>]\n"
        + "  StoryForge.App project location change --project <slug> --id <slug>\n"
        + "      --summary <text> [--episode <slug>] [--projects <dir>]\n"
        + "  StoryForge.App project canon propose --project <slug> --id <slug>\n"
        + "      --statement <text> --subject <text> --source <text>\n"
        + "      [--supersedes <slug>] [--projects <dir>]\n"
        + "  StoryForge.App project canon list --project <slug> [--projects <dir>]\n"
        + "  StoryForge.App project canon show --project <slug> --id <slug>\n"
        + "      [--projects <dir>]\n"
        + "  StoryForge.App project canon approve --project <slug> --id <slug>\n"
        + "      [--note <text>] [--projects <dir>]\n"
        + "  StoryForge.App project canon reject --project <slug> --id <slug>\n"
        + "      [--note <text>] [--projects <dir>]\n"
        + "  StoryForge.App project context --project <slug> --episode <slug>\n"
        + "      --brief <path> [--max-characters <n>] [--projects <dir>]\n"
        + "\n"
        + "episode generates and reviews a structured outline before a deterministic\n"
        + "scene plan. outline stores outline.json and outline.md; show prints one\n"
        + "outline and its review state; approve and reject record a durable decision\n"
        + "without rewriting the outline; plan refuses a draft or rejected outline and\n"
        + "writes scene-plan.json and scene-plan.md when approved. Use --project to\n"
        + "resolve project drafts and --episode to include story-bible context.\n"
        + "\n"
        + "episode assemble with --out builds a deterministic timeline from rendered\n"
        + "stills, voice, music and effects, then renders an H.264/AAC MP4 plus SRT\n"
        + "through the Python ffmpeg renderer. Without --out it assembles scene text.\n"
        + "\n"
        + "episode shots breaks an approved scene plan into a deterministic shot list\n"
        + "and generates one still per shot through the inference media contract. plan\n"
        + "writes shots.json and shots.md beside the scene plan and records shotPlan and\n"
        + "shot nodes; generate continues after a failed shot and reports it with its\n"
        + "shot id; style sets or prints the project's visual style bible. All three\n"
        + "require --project; plan and generate also need --outline, and plan requires\n"
        + "a style bible. generate requires exactly one of --shot <shot-id> to\n"
        + "regenerate one shot or --all for every shot.\n"
        + "\n"
        + "draft plans an outline and scene beats, then streams one episode to stdout\n"
        + "and writes drafts/<timestamp>-<id>/ with draft.md, plan-stage.json (plan prompt\n"
        + "version, hash and request provenance), record.json (brief, request parameters,\n"
        + "timing, engine provenance, lint, prompt version and attempt provenance) and lint findings\n"
        + "on stderr. Every draft also writes the planned outline.md and scene-NN.md and\n"
        + "record them in the project graph. If lint fails only on typed constraints,\n"
        + "one repair attempt is made and recorded; a draft that is only too short is\n"
        + "expanded up to twice, keeping the longest result. A failed replacement keeps\n"
        + "the best draft and records its reason. --provider and --model\n"
        + "pin the service selection; without them the service chooses what is available.\n"
        + "--local-only, --cloud-only, --prefer-local and --prefer-cloud add a hard or\n"
        + "soft locality constraint; --policy balanced|quality|cost|latency chooses the\n"
        + "ranking objective from measured scores. A model pin is a manual override.\n"
        + "\n"
        + "doctor reports service health, the available models and their output caps,\n"
        + "and with --brief whether the derived planning token budget fits any model. --provider\n"
        + "and --model restrict the check to a selected model. With --smoke it also\n"
        + "sends a tiny request using briefs/smoke.json, verifies a delta and token\n"
        + "usage, and reports load, first-token and total time.\n"
        + "\n"
        + "validate checks a brief without contacting the service. It reports every\n"
        + "bad JSON field by path and rejects a planning prompt over the character\n"
        + "limit, so a broken brief never costs engine time. With --project and no\n"
        + "--brief it checks the stored project instead, read-only and without\n"
        + "migrating, and prints project.db/<area>[/<field>] for each problem.\n"
        + "\n"
        + "compare prints one row per stored record: project/episode scope, artifact\n"
        + "type and identity, parent artifact version, words against target, lint\n"
        + "verdict, human rating, finish reason, tokens, budget, model, engine\n"
        + "provenance, speed and prompt version.\n"
        + "\n"
        + "diff compares two versions of one project artifact by version number.\n"
        + "Prose is shown as a deterministic line diff; an outline or scene plan\n"
        + "uses its structured JSON sidecar and reports field-level changes. Word\n"
        + "count, target and the latest matching QA report are shown for both\n"
        + "versions; no model is called.\n"
        + "\n"
        + "rate writes a 1-5 score and optional notes into an existing record, which is\n"
        + "the calibration data a model judge will later be measured against, and prints\n"
        + "the record's scope, artifact type and identity, and parent lineage.\n"
        + "\n"
        + "qa report writes an append-only deterministic QA report beside a saved draft,\n"
        + "or one scene from an outline-first episode, and prints its findings. The\n"
        + "report records the exact artifact content hash, word count, errors and\n"
        + "warnings. qa list prints the durable reports already stored for that\n"
        + "artifact. qa judge evaluates the same text against a strict rubric and\n"
        + "stores a new report with its scores, evidence, model, prompt version and\n"
        + "token usage. qa calibrate compares the latest judged draft with its human\n"
        + "rating and prints sample size, bias, agreement and correlation, plus an\n"
        + "explicit minimum-evidence flag. qa rate records a human score bound to\n"
        + "the artifact content hash, so a later edit cannot inherit it. qa review\n"
        + "records an append-only human decision bound to the same hash; reject and\n"
        + "revision decisions require notes. qa status prints the effective decision\n"
        + "or pending/stale state, and qa gate exits 3 unless the current content is\n"
        + "approved. qa continuity checks planned references, cast, knowledge and\n"
        + "approved canon; --ai adds a continuity judge that can only report findings,\n"
        + "never create or approve canon. A report is never overwritten; run QA\n"
        + "again to add another.\n"
        + "\n"
        + "revision request generates a complete replacement for one existing project\n"
        + "artifact version and writes it as the next version of the same family, with\n"
        + "a primary edge to the target and draft status. The original version and\n"
        + "record are never rewritten. revision list and show read the durable request\n"
        + "and append-only decision log. accept approves the generated version and\n"
        + "supersedes every other approved version in that artifact family; reject\n"
        + "marks only the generated version rejected; rollback supersedes the accepted\n"
        + "revision and restores the version approved when the request was made, or\n"
        + "the recorded target status when no version was approved. It refuses when\n"
        + "another version is currently approved. Rejection notes are required.\n"
        + "A decision is marked pending before the graph is updated; revision repair\n"
        + "restores a missing request node or finishes a pending decision after an\n"
        + "interruption. revision repair --discard-pending abandons a pending decision\n"
        + "that cannot be applied.\n"
        + "\n"
        + "voice manages the project's voice cast and pronunciation lexicon, then\n"
        + "renders dialogue line by line through the inference media contract. Speech,\n"
        + "pitch and loudness normalization happen in the Python service; render stores\n"
        + "each WAV under media/, links it to its scene, and rewrites voice/manifest.json.\n"
        + "Identical text with identical voice parameters is reused from cache. An\n"
        + "uncast character or an unknown speaker is reported with its line id.\n"
        + "\n"
        + "graph reads a project's persisted artifact graph without scanning draft\n"
        + "records. It opens the project read-only once; without --artifact it lists\n"
        + "every family and head. With --artifact it lists every stored version and the\n"
        + "head; --version prints one node, --inputs prints its direct inputs, and\n"
        + "--trace walks that version (or the head when no version is given) back\n"
        + "through the stored parent edges; a draft trace includes its outline and\n"
        + "scene versions when present.\n"
        + "\n"
        + "project create, open, list and show manage a per-project SQLite database\n"
        + "at projects/<id>/project.db. The database is schema version 8: project\n"
        + "identity, optional series, seasons and episodes hierarchy tables, the\n"
        + "artifact version graph, and the story bible with characters,\n"
        + "relationships, temporary character state, locations with their props,\n"
        + "conditions, characters and change history, and canon facts with\n"
        + "provenance and approval state. Local\n"
        + "hierarchy ids are lowercase slugs scoped to the project and have 1-based\n"
        + "contiguous positions within their sibling scope. A read-only v1 database\n"
        + "reports identity only until opened for writing and migrated. project\n"
        + "series, season and episode create append nodes; move changes sibling order;\n"
        + "project tree prints the hierarchy read-only with derived numbers. With\n"
        + "--project, draft writes under projects/<id>/drafts/ and both draft and\n"
        + "validate resolve project and\n"
        + "optional episode selection; --project and --drafts are mutually exclusive.\n"
        + "project list scans the workspace read-only; project show is an alias for\n"
        + "project open. project import --dry-run reads existing drafts/*/record.json\n"
        + "files and reports what a future import would accept; it writes nothing, and\n"
        + "actual import is not implemented yet. project graph backfill repairs draft\n"
        + "records that have no graph identity, including records committed before a\n"
        + "record attach failed; --dry-run reports the changes without writing.\n"
        + "project character manages the story bible. create appends a character in\n"
        + "story order and update edits it in place; list prints one row per character;\n"
        + "show prints one character with its relationships and temporary state; delete\n"
        + "removes the character and every relationship that names it. Repeat\n"
        + "--motivation or --knowledge to replace a list, and pass an empty value to\n"
        + "clear a field; an omitted option leaves the stored value alone. relate and\n"
        + "unrelate set or remove a relationship by target and kind, so repeating relate\n"
        + "with the same pair updates its description instead of adding a duplicate, and\n"
        + "an omitted --description keeps the stored one.\n"
        + "state set writes one episode or scene state and keeps the lists whose options\n"
        + "were omitted; state clear removes that state. show with --episode prints the\n"
        + "state in effect there and its origin: exact, inherited from the nearest\n"
        + "earlier scene, or the whole episode.\n"
        + "project location manages persistent places. create appends a location with\n"
        + "its description, layout, atmosphere, props, conditions and tied characters;\n"
        + "update edits it in place and keeps every omitted field; list prints one row\n"
        + "per location; show prints one location with its lists and change history;\n"
        + "delete removes it. change appends one summary with the current time and\n"
        + "leaves the description and layout alone, so a story event does not rewrite\n"
        + "what the place was. change may record the episode it belongs to with\n"
        + "--episode, which must be in the hierarchy; episode context treats only\n"
        + "changes from the same or an earlier episode as prior history. A location may\n"
        + "name only characters that exist in the project.\n"
        + "project canon records canon facts with provenance. propose stores a statement,\n"
        + "its subject and the artifact or run label it came from as a proposal,\n"
        + "optionally linking the fact it supersedes; list prints one row per fact with\n"
        + "its status, supersede link and approving successor; show prints one fact in\n"
        + "full. approve and reject record the decision time and an optional note and are\n"
        + "the only way a fact becomes authoritative or closed; a repeated decision exits\n"
        + "3, and a supersede link must name an existing fact. An approved successor\n"
        + "marks the earlier fact superseded without rewriting its status.\n"
        + "project context assembles one episode's context from the brief cast,\n"
        + "relationships, locations, approved canon and location history. It prints\n"
        + "every included item with its reason and lists optional items omitted for\n"
        + "the character budget (default 6000, set with --max-characters). Required\n"
        + "context that does not fit is an error, never truncated.\n"
        + "\n"
        + "The brief is a JSON object with a required title and premise, and optional\n"
        + "tone, targetMinutes, targetWords, cast and constraints (see briefs/example.json).\n"
        + "\n"
        + "Configuration is read from appsettings.json and overridden by environment\n"
        + "variables, for example:\n"
        + "  STORYFORGE__INFERENCE__BASEADDRESS=http://127.0.0.1:8098\n"
        + "\n"
        + "Exit codes: 0 success, 1 draft stream ended without a completion,\n"
        + "2 usage, 3 unusable brief, record or configuration, 4 inference service\n"
        + "failure, 5 doctor found problems, 130 cancelled.";

    /// <summary>Runs the command line and returns the process exit code.</summary>
    /// <remarks>
    /// Console logging goes to stderr so stdout carries command output only.
    /// No prompt or generated content is logged.
    /// </remarks>
    public static async Task<int> RunAsync(
        string[] args,
        TextWriter? standardOutput = null,
        TextWriter? standardError = null,
        bool? standardOutputIsTerminal = null)
    {
        var output = CreateOutputWriter(
            standardOutput ?? Console.Out,
            standardOutputIsTerminal
                ?? (standardOutput is null && !Console.IsOutputRedirected));
        // Diagnostics quote record fields and engine messages, so everything
        // written here is sanitized before it reaches the terminal.
        var error = new SanitizingTextWriter(standardError ?? Console.Error);

        if (args.Length > 0 && args[0] == "workflow")
        {
            return await RunWorkflowAsync(args, output, error).ConfigureAwait(false);
        }

        if (args.Length > 0 && args[0] == "episode")
        {
            return await RunEpisodeAsync(args, output, error).ConfigureAwait(false);
        }

        if (args.Length > 0 && args[0] == "qa")
        {
            return await RunQaAsync(args, output, error).ConfigureAwait(false);
        }

        if (args.Length > 0 && args[0] == "revision")
        {
            return await RunRevisionAsync(args, output, error).ConfigureAwait(false);
        }

        if (args.Length > 0 && args[0] == "job")
        {
            return await RunJobAsync(args, output, error).ConfigureAwait(false);
        }

        if (args.Length > 0 && args[0] == "batch")
        {
            return await RunBatchAsync(args, output, error).ConfigureAwait(false);
        }

        if (args.Length > 0 && args[0] == "export")
        {
            return await RunExportAsync(args, output, error).ConfigureAwait(false);
        }

        if (args.Length > 0 && args[0] == "web")
        {
            return await RunWebAsync(args, output, error).ConfigureAwait(false);
        }

        if (args.Length > 0 && args[0] == "tool")
        {
            return await RunToolAsync(args, output, error).ConfigureAwait(false);
        }

        if (args.Length > 0 && args[0] == "voice")
        {
            return await RunVoiceAsync(args, output, error).ConfigureAwait(false);
        }

        if (args.Length > 0 && args[0] == "music")
        {
            return await RunMusicAsync(args, output, error).ConfigureAwait(false);
        }

        if (args.Length > 0 && args[0] == "sfx")
        {
            return await RunSfxAsync(args, output, error).ConfigureAwait(false);
        }

        var parsed = CommandArguments.Parse(args);
        if (parsed.Kind == CommandKind.Help)
        {
            if (parsed.Error is not null)
            {
                await error.WriteLineAsync(parsed.Error).ConfigureAwait(false);
                await error.WriteLineAsync().ConfigureAwait(false);
                await error.WriteLineAsync(Usage).ConfigureAwait(false);
                return 2;
            }

            await output.WriteLineAsync(Usage).ConfigureAwait(false);
            return 0;
        }

        try
        {
            using var host = CreateHost(parsed.DraftsPath, parsed.ProjectsPath);
            using var cancellation = new CancellationTokenSource();
            ConsoleCancelEventHandler onCancel = (_, eventArgs) =>
            {
                eventArgs.Cancel = true;
                cancellation.Cancel();
            };

            Console.CancelKeyPress += onCancel;
            var target = new InferenceTarget(
                                parsed.ProviderId,
                                parsed.ModelId,
                                parsed.RequiredLocality,
                                parsed.PreferredLocality,
                                parsed.Objective);
            try
            {
                // Read the brief before opening a project for writing. An
                // unusable brief must not migrate the project database.
                EpisodeBrief? draftBrief = parsed.Kind == CommandKind.Draft
                    ? await BriefFile.ReadAsync(parsed.BriefPath!, cancellation.Token)
                        .ConfigureAwait(false)
                    : null;

                ProjectWorkspace? workspace = null;
                if ((parsed.Kind == CommandKind.Draft
                        || (parsed.Kind == CommandKind.Validate && parsed.BriefPath is not null))
                    && parsed.ProjectId is not null)
                {
                    workspace = await host.Services
                        .GetRequiredService<ProjectWorkspaceResolver>()
                        .ResolveAsync(
                            parsed.ProjectId,
                            parsed.EpisodeId,
                            forWriting: parsed.Kind == CommandKind.Draft,
                            cancellationToken: cancellation.Token)
                        .ConfigureAwait(false);
                }

                EpisodeContextBundle? draftContext = null;
                if (parsed.Kind == CommandKind.Draft
                    && draftBrief is not null
                    && workspace?.Episode is not null)
                {
                    // Project-scoped drafting is grounded in the same assembled
                    // context that `project context` exposes. Flat drafts keep
                    // their brief-only prompt, and a project draft without an
                    // episode has no episode context to assemble.
                    draftContext = await host.Services
                        .GetRequiredService<EpisodeContextProvider>()
                        .LoadAsync(
                            draftBrief,
                            workspace.Project.Project.Id,
                            workspace.Episode,
                            cancellation.Token)
                        .ConfigureAwait(false);
                }

                var draftStore = workspace is null
                    ? host.Services.GetRequiredService<DraftStore>()
                    : new DraftStore(
                        new DraftStoreOptions { Directory = workspace.DraftsDirectory },
                        host.Services.GetRequiredService<TimeProvider>());
                var draftScope = workspace?.DraftScope() ?? DraftRecordScope.Flat;

                DraftArtifactRecorder? DraftArtifacts() => workspace is null
                    ? null
                    : new DraftArtifactRecorder(new ArtifactGraphRepository(
                        new ProjectDatabase(workspace.Project.Directory)));

                ProjectToolRunner? ProjectTools() => workspace is null
                    ? null
                    : new ProjectToolRunner(
                        host.Services.GetRequiredService<StoryToolCatalog>(),
                        host.Services.GetRequiredService<StoryToolRunner>(),
                        workspace.Project.Directory,
                        host.Services.GetRequiredService<TimeProvider>());

                return parsed.Kind switch
                {
                    CommandKind.Draft => await host.Services
                        .GetRequiredService<DraftCommand>()
                        .ExecuteAsync(
                            draftBrief!,
                            target,
                            draftStore,
                            draftScope,
                            DraftArtifacts(),
                            draftContext,
                            output,
                            error,
                            cancellation.Token,
                            toolRunner: ProjectTools())
                        .ConfigureAwait(false),

                    CommandKind.Doctor => await host.Services
                        .GetRequiredService<DoctorCommand>()
                        .ExecuteAsync(
                            parsed.BriefPath,
                            parsed.Smoke,
                            target,
                            output,
                            error,
                            cancellation.Token)
                        .ConfigureAwait(false),

                    CommandKind.Validate => parsed.BriefPath is null
                        ? await host.Services
                            .GetRequiredService<ProjectValidateCommand>()
                            .ExecuteAsync(
                                parsed.ProjectId!,
                                output,
                                cancellation.Token)
                            .ConfigureAwait(false)
                        : await host.Services
                            .GetRequiredService<ValidateCommand>()
                            .ExecuteAsync(
                                parsed.BriefPath,
                                workspace,
                                output,
                                cancellation.Token)
                            .ConfigureAwait(false),

                    CommandKind.Compare => await host.Services
                        .GetRequiredService<CompareCommand>()
                        .ExecuteAsync(output, cancellation.Token)
                        .ConfigureAwait(false),

                    CommandKind.Diff => await host.Services
                        .GetRequiredService<ArtifactDiffCommand>()
                        .ExecuteAsync(
                            parsed.ProjectId!,
                            parsed.ArtifactId!,
                            parsed.FromArtifactVersion!.Value,
                            parsed.ToArtifactVersion!.Value,
                            output,
                            cancellation.Token)
                        .ConfigureAwait(false),

                    CommandKind.Rate => await host.Services
                        .GetRequiredService<RateCommand>()
                        .ExecuteAsync(
                            parsed.RecordId!,
                            parsed.Score!.Value,
                            parsed.Notes,
                            output,
                            cancellation.Token)
                        .ConfigureAwait(false),

                    CommandKind.Graph => await host.Services
                        .GetRequiredService<ArtifactGraphCommand>()
                        .ExecuteAsync(
                            parsed.ProjectId!,
                            parsed.ArtifactId,
                            parsed.ArtifactVersion,
                            parsed.Trace,
                            output,
                            parsed.Inputs,
                            cancellation.Token)
                        .ConfigureAwait(false),

                    CommandKind.ProjectCreate => await host.Services
                        .GetRequiredService<ProjectCommand>()
                        .CreateAsync(
                            parsed.ProjectId!,
                            parsed.ProjectTitle!,
                            output,
                            cancellation.Token)
                        .ConfigureAwait(false),

                    CommandKind.ProjectOpen => await host.Services
                        .GetRequiredService<ProjectCommand>()
                        .OpenAsync(
                            parsed.ProjectId!,
                            output,
                            cancellation.Token)
                        .ConfigureAwait(false),

                    CommandKind.ProjectList => await host.Services
                        .GetRequiredService<ProjectCommand>()
                        .ListAsync(output, cancellation.Token)
                        .ConfigureAwait(false),

                    CommandKind.ProjectImport => await host.Services
                        .GetRequiredService<ProjectCommand>()
                        .ImportAsync(
                            parsed.ProjectId!,
                            parsed.DraftsPath!,
                            output,
                            cancellation.Token)
                        .ConfigureAwait(false),

                    CommandKind.ProjectGraphBackfill => await host.Services
                        .GetRequiredService<ProjectGraphCommand>()
                        .BackfillAsync(
                            parsed.ProjectId!,
                            parsed.DryRun,
                            output,
                            cancellation.Token)
                        .ConfigureAwait(false),

                    CommandKind.ProjectSeriesCreate => await host.Services
                        .GetRequiredService<ProjectHierarchyCommand>()
                        .CreateSeriesAsync(
                            parsed.ProjectId!,
                            parsed.ProjectNodeId!,
                            parsed.ProjectTitle!,
                            output,
                            cancellation.Token)
                        .ConfigureAwait(false),

                    CommandKind.ProjectSeasonCreate => await host.Services
                        .GetRequiredService<ProjectHierarchyCommand>()
                        .CreateSeasonAsync(
                            parsed.ProjectId!,
                            parsed.SeriesId!,
                            parsed.ProjectNodeId!,
                            parsed.ProjectTitle!,
                            output,
                            cancellation.Token)
                        .ConfigureAwait(false),

                    CommandKind.ProjectEpisodeCreate => await host.Services
                        .GetRequiredService<ProjectHierarchyCommand>()
                        .CreateEpisodeAsync(
                            parsed.ProjectId!,
                            parsed.ProjectNodeId!,
                            parsed.ProjectTitle!,
                            parsed.SeriesId,
                            parsed.SeasonId,
                            output,
                            cancellation.Token)
                        .ConfigureAwait(false),

                    CommandKind.ProjectTree => await host.Services
                        .GetRequiredService<ProjectHierarchyCommand>()
                        .TreeAsync(
                            parsed.ProjectId!,
                            output,
                            cancellation.Token)
                        .ConfigureAwait(false),

                    CommandKind.ProjectSeriesMove => await host.Services
                        .GetRequiredService<ProjectHierarchyCommand>()
                        .MoveSeriesAsync(
                            parsed.ProjectId!,
                            parsed.ProjectNodeId!,
                            parsed.BeforeId,
                            parsed.AfterId,
                            output,
                            cancellation.Token)
                        .ConfigureAwait(false),

                    CommandKind.ProjectSeasonMove => await host.Services
                        .GetRequiredService<ProjectHierarchyCommand>()
                        .MoveSeasonAsync(
                            parsed.ProjectId!,
                            parsed.SeriesId!,
                            parsed.ProjectNodeId!,
                            parsed.BeforeId,
                            parsed.AfterId,
                            output,
                            cancellation.Token)
                        .ConfigureAwait(false),

                    CommandKind.ProjectEpisodeMove => await host.Services
                        .GetRequiredService<ProjectHierarchyCommand>()
                        .MoveEpisodeAsync(
                            parsed.ProjectId!,
                            parsed.ProjectNodeId!,
                            parsed.BeforeId,
                            parsed.AfterId,
                            output,
                            cancellation.Token)
                        .ConfigureAwait(false),

                    CommandKind.ProjectCharacterCreate => await host.Services
                        .GetRequiredService<ProjectCharacterCommand>()
                        .CreateAsync(
                            parsed.ProjectId!,
                            parsed.ProjectNodeId!,
                            ToCharacterEdit(parsed),
                            output,
                            cancellation.Token)
                        .ConfigureAwait(false),

                    CommandKind.ProjectCharacterList => await host.Services
                        .GetRequiredService<ProjectCharacterCommand>()
                        .ListAsync(parsed.ProjectId!, output, cancellation.Token)
                        .ConfigureAwait(false),

                    CommandKind.ProjectCharacterShow => await host.Services
                        .GetRequiredService<ProjectCharacterCommand>()
                        .ShowAsync(
                            parsed.ProjectId!,
                            parsed.ProjectNodeId!,
                            output,
                            parsed.EpisodeId,
                            parsed.SceneNumber,
                            cancellation.Token)
                        .ConfigureAwait(false),

                    CommandKind.ProjectCharacterUpdate => await host.Services
                        .GetRequiredService<ProjectCharacterCommand>()
                        .UpdateAsync(
                            parsed.ProjectId!,
                            parsed.ProjectNodeId!,
                            ToCharacterEdit(parsed),
                            output,
                            cancellation.Token)
                        .ConfigureAwait(false),

                    CommandKind.ProjectCharacterDelete => await host.Services
                        .GetRequiredService<ProjectCharacterCommand>()
                        .DeleteAsync(
                            parsed.ProjectId!,
                            parsed.ProjectNodeId!,
                            output,
                            cancellation.Token)
                        .ConfigureAwait(false),

                    CommandKind.ProjectCharacterRelate => await host.Services
                        .GetRequiredService<ProjectCharacterCommand>()
                        .RelateAsync(
                            parsed.ProjectId!,
                            parsed.ProjectNodeId!,
                            ToRelationshipEdit(parsed),
                            output,
                            cancellation.Token)
                        .ConfigureAwait(false),

                    CommandKind.ProjectCharacterUnrelate => await host.Services
                        .GetRequiredService<ProjectCharacterCommand>()
                        .UnrelateAsync(
                            parsed.ProjectId!,
                            parsed.ProjectNodeId!,
                            ToRelationshipEdit(parsed),
                            output,
                            cancellation.Token)
                        .ConfigureAwait(false),

                    CommandKind.ProjectCharacterStateSet => await host.Services
                        .GetRequiredService<ProjectCharacterCommand>()
                        .SetStateAsync(
                            parsed.ProjectId!,
                            parsed.ProjectNodeId!,
                            ToStateEdit(parsed),
                            output,
                            cancellation.Token)
                        .ConfigureAwait(false),

                    CommandKind.ProjectCharacterStateClear => await host.Services
                        .GetRequiredService<ProjectCharacterCommand>()
                        .ClearStateAsync(
                            parsed.ProjectId!,
                            parsed.ProjectNodeId!,
                            ToStateEdit(parsed),
                            output,
                            cancellation.Token)
                        .ConfigureAwait(false),

                    CommandKind.ProjectLocationCreate => await host.Services
                        .GetRequiredService<ProjectLocationCommand>()
                        .CreateAsync(
                            parsed.ProjectId!,
                            parsed.ProjectNodeId!,
                            ToLocationEdit(parsed),
                            output,
                            cancellation.Token)
                        .ConfigureAwait(false),

                    CommandKind.ProjectLocationList => await host.Services
                        .GetRequiredService<ProjectLocationCommand>()
                        .ListAsync(parsed.ProjectId!, output, cancellation.Token)
                        .ConfigureAwait(false),

                    CommandKind.ProjectLocationShow => await host.Services
                        .GetRequiredService<ProjectLocationCommand>()
                        .ShowAsync(
                            parsed.ProjectId!,
                            parsed.ProjectNodeId!,
                            output,
                            cancellation.Token)
                        .ConfigureAwait(false),

                    CommandKind.ProjectLocationUpdate => await host.Services
                        .GetRequiredService<ProjectLocationCommand>()
                        .UpdateAsync(
                            parsed.ProjectId!,
                            parsed.ProjectNodeId!,
                            ToLocationEdit(parsed),
                            output,
                            cancellation.Token)
                        .ConfigureAwait(false),

                    CommandKind.ProjectLocationDelete => await host.Services
                        .GetRequiredService<ProjectLocationCommand>()
                        .DeleteAsync(
                            parsed.ProjectId!,
                            parsed.ProjectNodeId!,
                            output,
                            cancellation.Token)
                        .ConfigureAwait(false),

                    CommandKind.ProjectLocationChange => await host.Services
                        .GetRequiredService<ProjectLocationCommand>()
                        .ChangeAsync(
                            parsed.ProjectId!,
                            parsed.ProjectNodeId!,
                            parsed.ChangeSummary!,
                            parsed.EpisodeId,
                            output,
                            cancellation.Token)
                        .ConfigureAwait(false),

                    CommandKind.ProjectCanonPropose => await host.Services
                        .GetRequiredService<ProjectCanonCommand>()
                        .ProposeAsync(
                            parsed.ProjectId!,
                            parsed.ProjectNodeId!,
                            ToCanonFactEdit(parsed),
                            output,
                            cancellation.Token)
                        .ConfigureAwait(false),

                    CommandKind.ProjectCanonList => await host.Services
                        .GetRequiredService<ProjectCanonCommand>()
                        .ListAsync(parsed.ProjectId!, output, cancellation.Token)
                        .ConfigureAwait(false),

                    CommandKind.ProjectCanonShow => await host.Services
                        .GetRequiredService<ProjectCanonCommand>()
                        .ShowAsync(
                            parsed.ProjectId!,
                            parsed.ProjectNodeId!,
                            output,
                            cancellation.Token)
                        .ConfigureAwait(false),

                    CommandKind.ProjectCanonApprove => await host.Services
                        .GetRequiredService<ProjectCanonCommand>()
                        .ApproveAsync(
                            parsed.ProjectId!,
                            parsed.ProjectNodeId!,
                            parsed.CanonDecisionNote,
                            output,
                            cancellation.Token)
                        .ConfigureAwait(false),

                    CommandKind.ProjectCanonReject => await host.Services
                        .GetRequiredService<ProjectCanonCommand>()
                        .RejectAsync(
                            parsed.ProjectId!,
                            parsed.ProjectNodeId!,
                            parsed.CanonDecisionNote,
                            output,
                            cancellation.Token)
                        .ConfigureAwait(false),

                    CommandKind.ProjectContext => await host.Services
                        .GetRequiredService<ProjectContextCommand>()
                        .ExecuteAsync(
                            parsed.ProjectId!,
                            parsed.EpisodeId!,
                            parsed.BriefPath!,
                            parsed.MaxCharacters,
                            output,
                            cancellation.Token)
                        .ConfigureAwait(false),

                    _ => throw new InvalidOperationException(
                        $"Unhandled command {parsed.Kind}."),
                };
            }
            finally
            {
                Console.CancelKeyPress -= onCancel;
            }
        }
        catch (OperationCanceledException)
        {
            await error.WriteLineAsync("Cancelled.").ConfigureAwait(false);
            return 130;
        }
        catch (InferenceServiceException exception)
        {
            await error.WriteLineAsync(string.Create(
                    CultureInfo.InvariantCulture,
                    $"Inference failed: {exception.Message} "
                    + $"(code={exception.ErrorCode ?? "none"}, status={exception.StatusCode?.ToString() ?? "none"}, "
                    + $"retryable={exception.Retryable})"))
                .ConfigureAwait(false);
            return 4;
        }
        catch (Exception exception) when (exception is HttpRequestException or TimeoutException)
        {
            await error.WriteLineAsync(
                    $"Inference service unavailable: {exception.Message}")
                .ConfigureAwait(false);
            return 4;
        }
        catch (EpisodeRenderException exception)
        {
            await error.WriteLineAsync(exception.Message).ConfigureAwait(false);
            return 4;
        }
        catch (Exception exception) when (
            exception is ArgumentException or IOException or UnauthorizedAccessException
            or JsonException or InvalidDataException or SqliteException
            or FormatException or OverflowException or InvalidCastException
            or ContextBudgetExceededException)
        {
            await error.WriteLineAsync(
                    $"Cannot run '{args[0]}': {exception.Message}")
                .ConfigureAwait(false);
            return 3;
        }
    }

    /// <summary>
    /// Wraps stdout only when it is a terminal. A pipe or file must keep the
    /// exact generated text, while a terminal must not receive escape sequences.
    /// </summary>
    internal static TextWriter CreateOutputWriter(TextWriter raw, bool isTerminal)
    {
        ArgumentNullException.ThrowIfNull(raw);
        return isTerminal ? new SanitizingTextWriter(raw) : raw;
    }

    internal static HostApplicationBuilderSettings HostSettings() => new()
    {
        // The working directory is not a trusted configuration source: a project
        // bundle can contain appsettings.json and redirect the inference endpoint.
        ContentRootPath = AppContext.BaseDirectory,
    };

    private static IHost CreateHost(string? draftsPath, string? projectsPath)
    {
        // Deliberately no args: the command line describes this tool, not
        // host configuration, and would otherwise be parsed as settings.
        var builder = Host.CreateApplicationBuilder(HostSettings());
        builder.Logging.ClearProviders();
        builder.Logging.AddConsole(options =>
            options.LogToStandardErrorThreshold = LogLevel.Trace);

        builder.Services.AddInferenceServiceClient(
            AppSetup.BindInferenceOptions(builder.Configuration));

        var draftsDirectory = draftsPath
            ?? AppSetup.BindDraftDirectory(builder.Configuration);
        var projectsDirectory = projectsPath
            ?? AppSetup.BindProjectsDirectory(builder.Configuration);

        builder.Services.AddSingleton(AppSetup.BindDraftingOptions(builder.Configuration));
        builder.Services.AddSingleton(TimeProvider.System);
        builder.Services.AddSingleton(new DraftStoreOptions { Directory = draftsDirectory });
        builder.Services.AddSingleton(new DraftLinter());
        builder.Services.AddSingleton<DraftStore>();
        builder.Services.AddSingleton<EpisodePromptBuilder>();
        builder.Services.AddSingleton<EpisodePlanningService>();
        builder.Services.AddSingleton<IEpisodePlanningService>(
            provider => provider.GetRequiredService<EpisodePlanningService>());
        builder.Services.AddSingleton<EpisodeDraftingService>();
        builder.Services.AddSingleton<IEpisodeDraftingService>(
            provider => provider.GetRequiredService<EpisodeDraftingService>());
        builder.Services.AddSingleton<EpisodeOutlineService>();
        builder.Services.AddSingleton<IEpisodeOutlineService>(
            provider => provider.GetRequiredService<EpisodeOutlineService>());
        builder.Services.AddSingleton<EpisodeCommand>();
        builder.Services.AddSingleton<DraftCommand>();
        builder.Services.AddSingleton<DoctorCommand>();
        builder.Services.AddSingleton<BriefValidator>();
        builder.Services.AddSingleton<ValidateCommand>();
        builder.Services.AddSingleton<CompareCommand>();
        builder.Services.AddSingleton<ArtifactDiffCommand>();
        builder.Services.AddSingleton<RateCommand>();
        builder.Services.AddSingleton<QaDeterministicChecker>();
        builder.Services.AddSingleton<QaTargetReader>();
        builder.Services.AddSingleton<QaReportStore>();
        builder.Services.AddSingleton<QaRatingStore>();
        builder.Services.AddSingleton<QaReviewStore>();
        builder.Services.AddSingleton<QaReviewCommand>();
        builder.Services.AddSingleton<QaContinuityChecker>();
        builder.Services.AddSingleton<QaContinuityCommand>();
        builder.Services.AddSingleton<QaJudge>();
        builder.Services.AddSingleton<IQaJudge>(
            provider => provider.GetRequiredService<QaJudge>());
        builder.Services.AddSingleton<QaContinuityJudge>();
        builder.Services.AddSingleton<IQaContinuityJudge>(
            provider => provider.GetRequiredService<QaContinuityJudge>());
        builder.Services.AddSingleton<QaCommand>();
        builder.Services.AddSingleton<QaCalibrationCommand>();
        builder.Services.AddSingleton<RevisionStore>();
        builder.Services.AddSingleton<ProjectArtifactContentReader>();
        builder.Services.AddSingleton<ArtifactRevisionService>();
        builder.Services.AddSingleton<IArtifactRevisionService>(
            provider => provider.GetRequiredService<ArtifactRevisionService>());
        builder.Services.AddSingleton<RevisionCommand>();
        builder.Services.AddSingleton<JobCommand>();
        builder.Services.AddSingleton<BatchScheduler>();
        builder.Services.AddSingleton<ProviderCapacityResolver>();
        builder.Services.AddSingleton<IProviderCapacityResolver>(
            provider => provider.GetRequiredService<ProviderCapacityResolver>());
        builder.Services.AddSingleton<BatchCommand>();
        builder.Services.AddSingleton<ArtifactGraphCommand>();
        builder.Services.AddSingleton(new ProjectStoreOptions { Directory = projectsDirectory });
        builder.Services.AddSingleton<SqliteProjectStore>();
        builder.Services.AddSingleton<ProjectWorkspaceResolver>();
        builder.Services.AddSingleton<LegacyDraftImportPlanner>();
        builder.Services.AddSingleton<ProjectCommand>();
        builder.Services.AddSingleton<ProjectGraphCommand>();
        builder.Services.AddSingleton<ProjectHierarchyCommand>();
        builder.Services.AddSingleton<ProjectCharacterCommand>();
        builder.Services.AddSingleton<ProjectLocationCommand>();
        builder.Services.AddSingleton<ProjectCanonCommand>();
        builder.Services.AddSingleton<ProjectValidator>();
        builder.Services.AddSingleton<ProjectValidateCommand>();
        builder.Services.AddSingleton<EpisodeContextAssembler>();
        builder.Services.AddSingleton<EpisodeContextProvider>();
        builder.Services.AddSingleton<ProjectContextCommand>();
        builder.Services.AddSingleton(new StoryToolCatalog(new IStoryTool[]
        {
            new CharacterExtractionTool(),
            new MediaGenerationTool(),
        }));
        builder.Services.AddSingleton<StoryToolRunner>();
        builder.Services.AddSingleton<ToolCommand>();

        return builder.Build();
    }

    private static async Task<int> RunWorkflowAsync(
        string[] args,
        TextWriter output,
        TextWriter error)
    {
        var parsed = WorkflowCommandArguments.Parse(args);
        if (parsed.Action == WorkflowAction.Help)
        {
            if (parsed.Error is not null)
            {
                await error.WriteLineAsync(parsed.Error).ConfigureAwait(false);
                return 2;
            }

            await output.WriteLineAsync(
                    "Use 'workflow types' to list contracts, or "
                    + "'workflow list [--workflows <dir>]' and "
                    + "'workflow validate [--workflows <dir>]' for packages.")
                .ConfigureAwait(false);
            return 0;
        }

        try
        {
            return await new WorkflowCommand()
                .ExecuteAsync(parsed, output, error)
                .ConfigureAwait(false);
        }
        catch (Exception exception) when (
            exception is ArgumentException or IOException or UnauthorizedAccessException)
        {
            await error.WriteLineAsync($"Cannot run 'workflow': {exception.Message}")
                .ConfigureAwait(false);
            return 3;
        }
    }

    private static async Task<int> RunToolAsync(
        string[] args,
        TextWriter output,
        TextWriter error)
    {
        var parsed = ToolCommandArguments.Parse(args);
        if (parsed.Action == ToolAction.Help)
        {
            if (parsed.Error is not null)
            {
                await error.WriteLineAsync(parsed.Error).ConfigureAwait(false);
                return 2;
            }

            await output.WriteLineAsync(
                    "Use 'tool list' or 'tool run --project <slug> --artifact <id> "
                    + "--version <n> [--tool <id>] [--projects <dir>]'.")
                .ConfigureAwait(false);
            return 0;
        }

        try
        {
            using var host = CreateHost(draftsPath: null, parsed.ProjectsPath);
            using var cancellation = new CancellationTokenSource();
            ConsoleCancelEventHandler onCancel = (_, eventArgs) =>
            {
                eventArgs.Cancel = true;
                cancellation.Cancel();
            };

            Console.CancelKeyPress += onCancel;
            return await host.Services
                .GetRequiredService<ToolCommand>()
                .ExecuteAsync(parsed, output, error, cancellation.Token)
                .ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is ArgumentException
            or InvalidDataException or InvalidOperationException or IOException
            or JsonException or SqliteException or KeyNotFoundException)
        {
            await error.WriteLineAsync($"Cannot run 'tool': {exception.Message}")
                .ConfigureAwait(false);
            return 3;
        }
    }

    private static async Task<int> RunEpisodeAsync(
        string[] args,
        TextWriter output,
        TextWriter error)
    {
        var parsed = EpisodeCommandArguments.Parse(args);
        if (parsed.Action == EpisodeAction.Help)
        {
            if (parsed.Error is not null)
            {
                await error.WriteLineAsync(parsed.Error).ConfigureAwait(false);
                await error.WriteLineAsync().ConfigureAwait(false);
                await error.WriteLineAsync(Usage).ConfigureAwait(false);
                return 2;
            }

            await output.WriteLineAsync(Usage).ConfigureAwait(false);
            return 0;
        }

        try
        {
            using var host = CreateHost(parsed.DraftsPath, parsed.ProjectsPath);
            using var cancellation = new CancellationTokenSource();
            ConsoleCancelEventHandler onCancel = (_, eventArgs) =>
            {
                eventArgs.Cancel = true;
                cancellation.Cancel();
            };

            Console.CancelKeyPress += onCancel;
            try
            {
                ProjectWorkspace? workspace = null;
                if (parsed.ProjectId is not null)
                {
                    workspace = await host.Services
                        .GetRequiredService<ProjectWorkspaceResolver>()
                        .ResolveAsync(
                            parsed.ProjectId,
                            parsed.EpisodeId,
                            forWriting: parsed.Action is EpisodeAction.Outline
                                or EpisodeAction.Approve
                                or EpisodeAction.Reject
                                or EpisodeAction.Plan
                                or EpisodeAction.Shots,
                            cancellationToken: cancellation.Token)
                        .ConfigureAwait(false);
                }

                var store = workspace is null
                    ? host.Services.GetRequiredService<DraftStore>()
                    : new DraftStore(
                        new DraftStoreOptions
                        {
                            Directory = workspace.DraftsDirectory,
                        },
                        host.Services.GetRequiredService<TimeProvider>());
                var command = host.Services.GetRequiredService<EpisodeCommand>();

                if (parsed.Action == EpisodeAction.Outline)
                {
                    var brief = await BriefFile
                        .ReadAsync(parsed.BriefPath!, cancellation.Token)
                        .ConfigureAwait(false);
                    EpisodeContextBundle? context = null;
                    if (workspace?.Episode is not null)
                    {
                        context = await host.Services
                            .GetRequiredService<EpisodeContextProvider>()
                            .LoadAsync(
                                brief,
                                workspace.Project.Project.Id,
                                workspace.Episode,
                                cancellation.Token)
                            .ConfigureAwait(false);
                    }

                    return await command
                        .OutlineAsync(
                            brief,
                            new InferenceTarget(
                                parsed.ProviderId,
                                parsed.ModelId,
                                parsed.RequiredLocality,
                                parsed.PreferredLocality,
                                parsed.Objective),
                            store,
                            workspace?.DraftScope() ?? DraftRecordScope.Flat,
                            context,
                            output,
                            cancellation.Token,
                            workspace is null
                                ? null
                                : new ArtifactGraphRepository(new ProjectDatabase(
                                    workspace.Project.Directory)))
                        .ConfigureAwait(false);
                }

                if (parsed.Action == EpisodeAction.Shots)
                {
                    if (workspace is null)
                    {
                        throw new InvalidOperationException(
                            "Episode shots requires a project.");
                    }

                    var artifacts = new ArtifactGraphRepository(
                        new ProjectDatabase(workspace.Project.Directory));
                    return parsed.ShotsAction switch
                    {
                        EpisodeShotsAction.Plan => await command
                            .PlanShotsAsync(
                                parsed.Id!,
                                workspace,
                                store,
                                artifacts,
                                output,
                                cancellation.Token)
                            .ConfigureAwait(false),
                        EpisodeShotsAction.Generate => await command
                            .GenerateStillsAsync(
                                parsed.Id!,
                                workspace,
                                store,
                                artifacts,
                                parsed.ShotId,
                                parsed.AllShots,
                                parsed.ShotsEngineId,
                                output,
                                cancellation.Token)
                            .ConfigureAwait(false),
                        EpisodeShotsAction.Style => await command
                            .StyleAsync(
                                workspace,
                                parsed.VisualStyle,
                                parsed.Palette,
                                parsed.Era,
                                parsed.AspectRatio,
                                parsed.CharacterReferences ?? Array.Empty<string>(),
                                output,
                                cancellation.Token)
                            .ConfigureAwait(false),
                        _ => throw new InvalidOperationException(
                            $"Unhandled episode shots action {parsed.ShotsAction}."),
                    };
                }

                return parsed.Action switch
                {
                    EpisodeAction.Show => await command
                        .ShowAsync(parsed.Id!, store, output, cancellation.Token)
                        .ConfigureAwait(false),
                    EpisodeAction.Approve => await command
                        .ApproveAsync(
                            parsed.Id!, parsed.Approver, parsed.Notes, store, output,
                            cancellation.Token,
                            workspace is null
                                ? null
                                : new ArtifactGraphRepository(new ProjectDatabase(
                                    workspace.Project.Directory)))
                        .ConfigureAwait(false),
                    EpisodeAction.Reject => await command
                        .RejectAsync(
                            parsed.Id!, parsed.Approver, parsed.Notes, store, output,
                            cancellation.Token,
                            workspace is null
                                ? null
                                : new ArtifactGraphRepository(new ProjectDatabase(
                                    workspace.Project.Directory)))
                        .ConfigureAwait(false),
                    EpisodeAction.Plan => await command
                        .PlanAsync(
                            parsed.Id!,
                            store,
                            output,
                            cancellation.Token,
                            workspace is null
                                ? null
                                : new ArtifactGraphRepository(new ProjectDatabase(
                                    workspace.Project.Directory)))
                        .ConfigureAwait(false),
                    EpisodeAction.Generate => await command
                        .GenerateAsync(
                            parsed.Id!,
                            parsed.SceneId,
                            new InferenceTarget(
                                parsed.ProviderId,
                                parsed.ModelId,
                                parsed.RequiredLocality,
                                parsed.PreferredLocality,
                                parsed.Objective),
                            store,
                            output,
                            cancellation.Token,
                            workspace is null
                                ? null
                                : new ArtifactGraphRepository(new ProjectDatabase(
                                    workspace.Project.Directory)))
                        .ConfigureAwait(false),
                    EpisodeAction.Assemble when parsed.OutPath is not null => await new AssemblyCommand(
                            host.Services.GetRequiredService<ProjectWorkspaceResolver>(),
                            new PythonEpisodeRenderer(),
                            host.Services.GetRequiredService<TimeProvider>())
                        .RenderAsync(
                            parsed.ProjectId!,
                            parsed.EpisodeId,
                            parsed.Id!,
                            parsed.OutPath,
                            parsed.Fps,
                            parsed.LoudnessLufs,
                            output,
                            cancellation.Token)
                        .ConfigureAwait(false),
                    EpisodeAction.Assemble => await command
                        .AssembleAsync(parsed.Id!, store, output, cancellation.Token)
                        .ConfigureAwait(false),
                    _ => throw new InvalidOperationException(
                        $"Unhandled episode action {parsed.Action}."),
                };
            }
            finally
            {
                Console.CancelKeyPress -= onCancel;
            }
        }
        catch (OperationCanceledException)
        {
            await error.WriteLineAsync("Cancelled.").ConfigureAwait(false);
            return 130;
        }
        catch (InferenceServiceException exception)
        {
            await error.WriteLineAsync(string.Create(
                    CultureInfo.InvariantCulture,
                    $"Inference failed: {exception.Message} "
                    + $"(code={exception.ErrorCode ?? "none"}, status={exception.StatusCode?.ToString() ?? "none"}, "
                    + $"retryable={exception.Retryable})"))
                .ConfigureAwait(false);
            return 4;
        }
        catch (Exception exception) when (exception is HttpRequestException or TimeoutException)
        {
            await error.WriteLineAsync(
                    $"Inference service unavailable: {exception.Message}")
                .ConfigureAwait(false);
            return 4;
        }
        catch (EpisodeRenderException exception)
        {
            await error.WriteLineAsync(exception.Message).ConfigureAwait(false);
            return 4;
        }
        catch (Exception exception) when (
            exception is ArgumentException or IOException or UnauthorizedAccessException
            or JsonException or InvalidDataException or SqliteException
            or FormatException or OverflowException or InvalidCastException
            or InvalidOperationException or ContextBudgetExceededException)
        {
            await error.WriteLineAsync(
                    $"Cannot run '{args[0]}': {exception.Message}")
                .ConfigureAwait(false);
            return 3;
        }
    }

    private static async Task<int> RunRevisionAsync(
        string[] args,
        TextWriter output,
        TextWriter error)
    {
        var parsed = RevisionCommandArguments.Parse(args);
        if (parsed.Action == RevisionAction.Help)
        {
            if (parsed.Error is not null)
            {
                await error.WriteLineAsync(parsed.Error).ConfigureAwait(false);
                await error.WriteLineAsync().ConfigureAwait(false);
                await error.WriteLineAsync(Usage).ConfigureAwait(false);
                return 2;
            }

            await output.WriteLineAsync(Usage).ConfigureAwait(false);
            return 0;
        }

        try
        {
            using var host = CreateHost(draftsPath: null, parsed.ProjectsPath);
            using var cancellation = new CancellationTokenSource();
            ConsoleCancelEventHandler onCancel = (_, eventArgs) =>
            {
                eventArgs.Cancel = true;
                cancellation.Cancel();
            };

            Console.CancelKeyPress += onCancel;
            try
            {
                var command = host.Services.GetRequiredService<RevisionCommand>();
                return parsed.Action switch
                {
                    RevisionAction.Request => await command
                        .RequestAsync(
                            parsed.ProjectId!,
                            parsed.ArtifactId!,
                            parsed.Version!.Value,
                            parsed.Instruction!,
                            parsed.Author!,
                            parsed.Reason!,
                            new InferenceTarget(
                                parsed.ProviderId,
                                parsed.ModelId,
                                parsed.RequiredLocality,
                                parsed.PreferredLocality,
                                parsed.Objective),
                            output,
                            cancellation.Token)
                        .ConfigureAwait(false),
                    RevisionAction.List => await command
                        .ListAsync(parsed.ProjectId!, output, cancellation.Token)
                        .ConfigureAwait(false),
                    RevisionAction.Show => await command
                        .ShowAsync(
                            parsed.ProjectId!,
                            parsed.RevisionId!,
                            output,
                            cancellation.Token)
                        .ConfigureAwait(false),
                    RevisionAction.Accept => await command
                        .AcceptAsync(
                            parsed.ProjectId!,
                            parsed.RevisionId!,
                            parsed.Reviewer!,
                            parsed.Notes,
                            output,
                            cancellation.Token)
                        .ConfigureAwait(false),
                    RevisionAction.Reject => await command
                        .RejectAsync(
                            parsed.ProjectId!,
                            parsed.RevisionId!,
                            parsed.Reviewer!,
                            parsed.Notes!,
                            output,
                            cancellation.Token)
                        .ConfigureAwait(false),
                    RevisionAction.Rollback => await command
                        .RollbackAsync(
                            parsed.ProjectId!,
                            parsed.RevisionId!,
                            parsed.Reviewer!,
                            parsed.Notes,
                            output,
                            cancellation.Token)
                        .ConfigureAwait(false),
                    RevisionAction.Repair => await command
                        .RepairAsync(
                            parsed.ProjectId!,
                            output,
                            parsed.DiscardPendingDecision,
                            cancellation.Token)
                        .ConfigureAwait(false),
                    _ => throw new InvalidOperationException(
                        $"Unhandled revision action {parsed.Action}."),
                };
            }
            finally
            {
                Console.CancelKeyPress -= onCancel;
            }
        }
        catch (OperationCanceledException)
        {
            await error.WriteLineAsync("Cancelled.").ConfigureAwait(false);
            return 130;
        }
        catch (InferenceServiceException exception)
        {
            await error.WriteLineAsync(string.Create(
                    CultureInfo.InvariantCulture,
                    $"Inference failed: {exception.Message} "
                    + $"(code={exception.ErrorCode ?? "none"}, status={exception.StatusCode?.ToString() ?? "none"}, "
                    + $"retryable={exception.Retryable})"))
                .ConfigureAwait(false);
            return 4;
        }
        catch (Exception exception) when (exception is HttpRequestException or TimeoutException)
        {
            await error.WriteLineAsync(
                    $"Inference service unavailable: {exception.Message}")
                .ConfigureAwait(false);
            return 4;
        }
        catch (EpisodeRenderException exception)
        {
            await error.WriteLineAsync(exception.Message).ConfigureAwait(false);
            return 4;
        }
        catch (Exception exception) when (
            exception is ArgumentException or IOException or UnauthorizedAccessException
            or JsonException or InvalidDataException or FormatException
            or OverflowException or InvalidCastException or InvalidOperationException)
        {
            await error.WriteLineAsync(
                    $"Cannot run '{args[0]}': {exception.Message}")
                .ConfigureAwait(false);
            return 3;
        }
    }

    private static async Task<int> RunExportAsync(
        string[] args,
        TextWriter output,
        TextWriter error)
    {
        ExportCommandArguments parsed;
        try
        {
            parsed = ExportCommandArguments.Parse(args.Skip(1).ToArray());
        }
        catch (ArgumentException exception)
        {
            await error.WriteLineAsync(exception.Message).ConfigureAwait(false);
            await error.WriteLineAsync().ConfigureAwait(false);
            await error.WriteLineAsync(Usage).ConfigureAwait(false);
            return 2;
        }

        if (parsed.Action == ExportAction.Help)
        {
            if (parsed.Error is not null)
            {
                await error.WriteLineAsync(parsed.Error).ConfigureAwait(false);
                await error.WriteLineAsync().ConfigureAwait(false);
                await error.WriteLineAsync(Usage).ConfigureAwait(false);
                return 2;
            }

            await output.WriteLineAsync(Usage).ConfigureAwait(false);
            return 0;
        }

        try
        {
            using var host = CreateHost(draftsPath: null, parsed.ProjectsPath);
            var command = new ExportCommand(
                host.Services.GetRequiredService<SqliteProjectStore>(),
                host.Services.GetRequiredService<TimeProvider>());

            switch (parsed.Action)
            {
                case ExportAction.Episode:
                {
                    var file = await command
                        .ExportEpisodeAsync(
                            parsed.ProjectId!,
                            parsed.EpisodeId!,
                            parsed.ProfileName,
                            parsed.OutputPath!)
                        .ConfigureAwait(false);
                    await output.WriteLineAsync(
                            $"exported: {file.Path} ({file.Document.EpisodeCount} episode(s), "
                            + $"{file.Document.Format.ToString().ToLowerInvariant()})")
                        .ConfigureAwait(false);
                    return 0;
                }

                case ExportAction.Season:
                {
                    var file = await command
                        .ExportSeasonAsync(
                            parsed.ProjectId!,
                            parsed.SeasonId!,
                            parsed.ProfileName,
                            parsed.OutputPath!)
                        .ConfigureAwait(false);
                    await output.WriteLineAsync(
                            $"exported: {file.Path} ({file.Document.EpisodeCount} episode(s), "
                            + $"{file.Document.Format.ToString().ToLowerInvariant()})")
                        .ConfigureAwait(false);
                    return 0;
                }

                case ExportAction.Credits:
                    await command
                        .SaveCreditsAsync(
                            parsed.ProjectId!,
                            ProjectCredits.Create(parsed.Credits, parsed.RollingCredits))
                        .ConfigureAwait(false);
                    await output.WriteLineAsync("credits: saved").ConfigureAwait(false);
                    return 0;

                case ExportAction.Profile:
                    await command
                        .SaveProfileAsync(parsed.ProjectId!, parsed.Profile!)
                        .ConfigureAwait(false);
                    await output.WriteLineAsync(
                            $"profile: saved '{parsed.Profile!.Name}'")
                        .ConfigureAwait(false);
                    return 0;

                case ExportAction.Settings:
                {
                    var settings = await command
                        .ReadSettingsAsync(parsed.ProjectId!)
                        .ConfigureAwait(false);
                    await output.WriteLineAsync(
                            JsonSerializer.Serialize(settings, SettingsJsonOptions))
                        .ConfigureAwait(false);
                    return 0;
                }

                default:
                    throw new InvalidOperationException(
                        $"Unhandled export action {parsed.Action}.");
            }
        }
        catch (OperationCanceledException)
        {
            await error.WriteLineAsync("Cancelled.").ConfigureAwait(false);
            return 130;
        }
        catch (Exception exception) when (
            exception is ArgumentException or IOException or UnauthorizedAccessException
            or JsonException or InvalidDataException or FormatException
            or OverflowException or InvalidCastException or InvalidOperationException)
        {
            await error.WriteLineAsync(
                    $"Cannot run '{args[0]}': {exception.Message}")
                .ConfigureAwait(false);
            return 3;
        }
    }

    private static async Task<int> RunWebAsync(
        string[] args,
        TextWriter output,
        TextWriter error)
    {
        WebCommandOptions options;
        try
        {
            options = WebCommandOptions.Parse(args.Skip(1).ToArray());
        }
        catch (ArgumentException exception)
        {
            await error.WriteLineAsync(exception.Message).ConfigureAwait(false);
            return 2;
        }

        try
        {
            using var host = CreateHost(draftsPath: null, options.ProjectsDirectory);
            using var cancellation = new CancellationTokenSource();
            ConsoleCancelEventHandler onCancel = (_, eventArgs) =>
            {
                eventArgs.Cancel = true;
                cancellation.Cancel();
            };

            Console.CancelKeyPress += onCancel;
            try
            {
                var command = new WebCommand(
                    host.Services.GetRequiredService<SqliteProjectStore>(),
                    host.Services.GetRequiredService<TimeProvider>());
                return await command.RunAsync(options, output, cancellation.Token)
                    .ConfigureAwait(false);
            }
            finally
            {
                Console.CancelKeyPress -= onCancel;
            }
        }
        catch (OperationCanceledException)
        {
            await error.WriteLineAsync("Cancelled.").ConfigureAwait(false);
            return 130;
        }
        catch (Exception exception) when (
            exception is ArgumentException or IOException or UnauthorizedAccessException
            or InvalidOperationException)
        {
            await error.WriteLineAsync(
                    $"Cannot run '{args[0]}': {exception.Message}")
                .ConfigureAwait(false);
            return 3;
        }
    }

    private static readonly JsonSerializerOptions SettingsJsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    private static async Task<int> RunBatchAsync(
        string[] args,
        TextWriter output,
        TextWriter error)
    {
        var parsed = BatchCommandArguments.Parse(args);
        if (parsed.Action == BatchAction.Help)
        {
            if (parsed.Error is not null)
            {
                await error.WriteLineAsync(parsed.Error).ConfigureAwait(false);
                await error.WriteLineAsync().ConfigureAwait(false);
                await error.WriteLineAsync(Usage).ConfigureAwait(false);
                return 2;
            }

            await output.WriteLineAsync(Usage).ConfigureAwait(false);
            return 0;
        }

        try
        {
            using var host = CreateHost(draftsPath: null, parsed.ProjectsPath);
            using var cancellation = new CancellationTokenSource();
            ConsoleCancelEventHandler onCancel = (_, eventArgs) =>
            {
                eventArgs.Cancel = true;
                cancellation.Cancel();
            };

            Console.CancelKeyPress += onCancel;
            try
            {
                var command = host.Services.GetRequiredService<BatchCommand>();
                return parsed.Action switch
                {
                    BatchAction.Start => await command
                        .StartAsync(
                            parsed.ProjectId!,
                            parsed.ManifestPath!,
                            parsed.Concurrency,
                            QaSamplingPlan.Parse(parsed.QaSample) with
                            {
                                Seed = parsed.QaSampleSeed,
                            },
                            new InferenceTarget(
                                parsed.ProviderId,
                                parsed.ModelId,
                                parsed.RequiredLocality,
                                parsed.PreferredLocality,
                                parsed.Objective),
                            output,
                            error,
                            cancellation.Token)
                        .ConfigureAwait(false),
                    BatchAction.Status => await command
                        .StatusAsync(
                            parsed.ProjectId!,
                            parsed.BatchId!,
                            output,
                            cancellation.Token)
                        .ConfigureAwait(false),
                    BatchAction.Resume => await command
                        .ResumeAsync(
                            parsed.ProjectId!,
                            parsed.BatchId!,
                            new InferenceTarget(
                                parsed.ProviderId,
                                parsed.ModelId,
                                parsed.RequiredLocality,
                                parsed.PreferredLocality,
                                parsed.Objective),
                            output,
                            cancellation.Token)
                        .ConfigureAwait(false),
                    BatchAction.List => await command
                        .ListAsync(parsed.ProjectId!, output, cancellation.Token)
                        .ConfigureAwait(false),
                    _ => throw new InvalidOperationException(
                        $"Unhandled batch action {parsed.Action}."),
                };
            }
            finally
            {
                Console.CancelKeyPress -= onCancel;
            }
        }
        catch (OperationCanceledException)
        {
            await error.WriteLineAsync("Cancelled.").ConfigureAwait(false);
            return 130;
        }
        catch (InferenceServiceException exception)
        {
            await error.WriteLineAsync(string.Create(
                    CultureInfo.InvariantCulture,
                    $"Inference failed: {exception.Message} "
                    + $"(code={exception.ErrorCode ?? "none"}, status={exception.StatusCode?.ToString() ?? "none"}, "
                    + $"retryable={exception.Retryable})"))
                .ConfigureAwait(false);
            return 4;
        }
        catch (Exception exception) when (exception is HttpRequestException or TimeoutException)
        {
            await error.WriteLineAsync(
                    $"Inference service unavailable: {exception.Message}")
                .ConfigureAwait(false);
            return 4;
        }
        catch (EpisodeRenderException exception)
        {
            await error.WriteLineAsync(exception.Message).ConfigureAwait(false);
            return 4;
        }
        catch (Exception exception) when (
            exception is ArgumentException or IOException or UnauthorizedAccessException
            or JsonException or InvalidDataException or FormatException
            or OverflowException or InvalidCastException or InvalidOperationException)
        {
            await error.WriteLineAsync(
                    $"Cannot run '{args[0]}': {exception.Message}")
                .ConfigureAwait(false);
            return 3;
        }
    }

    private static async Task<int> RunJobAsync(
        string[] args,
        TextWriter output,
        TextWriter error)
    {
        var parsed = JobCommandArguments.Parse(args);
        if (parsed.Action == JobAction.Help)
        {
            if (parsed.Error is not null)
            {
                await error.WriteLineAsync(parsed.Error).ConfigureAwait(false);
                await error.WriteLineAsync().ConfigureAwait(false);
                await error.WriteLineAsync(Usage).ConfigureAwait(false);
                return 2;
            }

            await output.WriteLineAsync(Usage).ConfigureAwait(false);
            return 0;
        }

        try
        {
            using var host = CreateHost(draftsPath: null, parsed.ProjectsPath);
            using var cancellation = new CancellationTokenSource();
            ConsoleCancelEventHandler onCancel = (_, eventArgs) =>
            {
                eventArgs.Cancel = true;
                cancellation.Cancel();
            };

            Console.CancelKeyPress += onCancel;
            try
            {
                var command = host.Services.GetRequiredService<JobCommand>();
                return parsed.Action switch
                {
                    JobAction.Start => await command
                        .StartAsync(
                            parsed.ProjectId!,
                            parsed.EpisodeId,
                            parsed.BriefPath!,
                            new InferenceTarget(
                                parsed.ProviderId,
                                parsed.ModelId,
                                parsed.RequiredLocality,
                                parsed.PreferredLocality,
                                parsed.Objective),
                            output,
                            error,
                            cancellation.Token)
                        .ConfigureAwait(false),
                    JobAction.List => await command
                        .ListAsync(parsed.ProjectId!, output, cancellation.Token)
                        .ConfigureAwait(false),
                    JobAction.Status => await command
                        .StatusAsync(
                            parsed.ProjectId!,
                            parsed.JobId!,
                            output,
                            cancellation.Token)
                        .ConfigureAwait(false),
                    JobAction.Cancel => await command
                        .CancelAsync(
                            parsed.ProjectId!,
                            parsed.JobId!,
                            output,
                            cancellation.Token)
                        .ConfigureAwait(false),
                    JobAction.Resume => await command
                        .ResumeAsync(
                            parsed.ProjectId!,
                            parsed.JobId!,
                            new InferenceTarget(
                                parsed.ProviderId,
                                parsed.ModelId,
                                parsed.RequiredLocality,
                                parsed.PreferredLocality,
                                parsed.Objective),
                            output,
                            error,
                            cancellation.Token)
                        .ConfigureAwait(false),
                    _ => throw new InvalidOperationException(
                        $"Unhandled job action {parsed.Action}."),
                };
            }
            finally
            {
                Console.CancelKeyPress -= onCancel;
            }
        }
        catch (OperationCanceledException)
        {
            await error.WriteLineAsync("Cancelled.").ConfigureAwait(false);
            return 130;
        }
        catch (InferenceServiceException exception)
        {
            await error.WriteLineAsync(string.Create(
                    CultureInfo.InvariantCulture,
                    $"Inference failed: {exception.Message} "
                    + $"(code={exception.ErrorCode ?? "none"}, status={exception.StatusCode?.ToString() ?? "none"}, "
                    + $"retryable={exception.Retryable})"))
                .ConfigureAwait(false);
            return 4;
        }
        catch (Exception exception) when (exception is HttpRequestException or TimeoutException)
        {
            await error.WriteLineAsync(
                    $"Inference service unavailable: {exception.Message}")
                .ConfigureAwait(false);
            return 4;
        }
        catch (EpisodeRenderException exception)
        {
            await error.WriteLineAsync(exception.Message).ConfigureAwait(false);
            return 4;
        }
        catch (Exception exception) when (
            exception is ArgumentException or IOException or UnauthorizedAccessException
            or JsonException or InvalidDataException or FormatException
            or OverflowException or InvalidCastException or InvalidOperationException)
        {
            await error.WriteLineAsync(
                    $"Cannot run '{args[0]}': {exception.Message}")
                .ConfigureAwait(false);
            return 3;
        }
    }

    private static async Task<int> RunVoiceAsync(
        string[] args,
        TextWriter output,
        TextWriter error)
    {
        var parsed = VoiceCommandArguments.Parse(args);
        if (parsed.Action == VoiceAction.Help)
        {
            if (parsed.Error is not null)
            {
                await error.WriteLineAsync(parsed.Error).ConfigureAwait(false);
                await error.WriteLineAsync().ConfigureAwait(false);
                await error.WriteLineAsync(Usage).ConfigureAwait(false);
                return 2;
            }

            await output.WriteLineAsync(Usage).ConfigureAwait(false);
            return 0;
        }

        using var host = CreateHost(draftsPath: null, parsed.ProjectsPath);
        using var cancellation = new CancellationTokenSource();
        ConsoleCancelEventHandler onCancel = (_, eventArgs) =>
        {
            eventArgs.Cancel = true;
            cancellation.Cancel();
        };

        Console.CancelKeyPress += onCancel;
        try
        {
            var command = new VoiceCommand(
                host.Services.GetRequiredService<IInferenceServiceClient>(),
                host.Services.GetRequiredService<ProjectWorkspaceResolver>(),
                host.Services.GetRequiredService<TimeProvider>());

            return parsed.Action switch
            {
                VoiceAction.CastSet => await command
                    .CastSetAsync(
                        parsed.ProjectId!,
                        new VoiceCastEntry
                        {
                            CharacterId = parsed.CharacterId!,
                            Engine = parsed.Engine!,
                            VoiceId = parsed.VoiceId!,
                            Rate = parsed.Rate ?? 1.0,
                            Pitch = parsed.Pitch ?? 0.0,
                            LoudnessDbfs = parsed.Loudness ?? -18.0,
                        },
                        output,
                        cancellation.Token)
                    .ConfigureAwait(false),
                VoiceAction.CastShow => await command
                    .CastShowAsync(parsed.ProjectId!, output, cancellation.Token)
                    .ConfigureAwait(false),
                VoiceAction.LexiconSet => await command
                    .LexiconSetAsync(
                        parsed.ProjectId!,
                        parsed.Term!,
                        parsed.Replacement!,
                        output,
                        cancellation.Token)
                    .ConfigureAwait(false),
                VoiceAction.LexiconShow => await command
                    .LexiconShowAsync(parsed.ProjectId!, output, cancellation.Token)
                    .ConfigureAwait(false),
                VoiceAction.Render => await command
                    .RenderAsync(
                        parsed.ProjectId!,
                        parsed.EpisodeId,
                        parsed.OutlineId!,
                        parsed.LineId,
                        parsed.AllLines,
                        output,
                        cancellation.Token)
                    .ConfigureAwait(false),
                _ => throw new InvalidOperationException(
                    $"Unhandled voice action {parsed.Action}."),
            };
        }
        catch (OperationCanceledException)
        {
            return 130;
        }
        catch (InvalidDataException exception)
        {
            await error.WriteLineAsync(exception.Message).ConfigureAwait(false);
            return 3;
        }
        catch (InferenceServiceException exception)
        {
            await error.WriteLineAsync(exception.Message).ConfigureAwait(false);
            return 4;
        }
        finally
        {
            Console.CancelKeyPress -= onCancel;
        }
    }

    private static async Task<int> RunMusicAsync(
        string[] args,
        TextWriter output,
        TextWriter error)
    {
        var parsed = MusicCommandArguments.Parse(args);
        if (parsed.Action == MusicAction.Help)
        {
            if (parsed.Error is not null)
            {
                await error.WriteLineAsync(parsed.Error).ConfigureAwait(false);
                await error.WriteLineAsync().ConfigureAwait(false);
                await error.WriteLineAsync(Usage).ConfigureAwait(false);
                return 2;
            }

            await output.WriteLineAsync(Usage).ConfigureAwait(false);
            return 0;
        }

        using var host = CreateHost(draftsPath: null, parsed.ProjectsPath);
        using var cancellation = new CancellationTokenSource();
        ConsoleCancelEventHandler onCancel = (_, eventArgs) =>
        {
            eventArgs.Cancel = true;
            cancellation.Cancel();
        };

        Console.CancelKeyPress += onCancel;
        try
        {
            var command = new MusicCommand(
                host.Services.GetRequiredService<IInferenceServiceClient>(),
                host.Services.GetRequiredService<ProjectWorkspaceResolver>(),
                host.Services.GetRequiredService<TimeProvider>());

            return parsed.Action switch
            {
                MusicAction.Plan => await command
                    .PlanAsync(parsed.ProjectId!, parsed.OutlineId!, output, cancellation.Token)
                    .ConfigureAwait(false),
                MusicAction.Cues => await command
                    .CuesAsync(parsed.ProjectId!, parsed.OutlineId!, output, cancellation.Token)
                    .ConfigureAwait(false),
                MusicAction.Render => await command
                    .RenderAsync(
                        parsed.ProjectId!,
                        parsed.EpisodeId,
                        parsed.OutlineId!,
                        parsed.CueId,
                        parsed.AllCues,
                        parsed.Engine,
                        output,
                        cancellation.Token)
                    .ConfigureAwait(false),
                _ => throw new InvalidOperationException(
                    $"Unhandled music action {parsed.Action}."),
            };
        }
        catch (OperationCanceledException)
        {
            return 130;
        }
        catch (InvalidDataException exception)
        {
            await error.WriteLineAsync(exception.Message).ConfigureAwait(false);
            return 3;
        }
        catch (InferenceServiceException exception)
        {
            await error.WriteLineAsync(exception.Message).ConfigureAwait(false);
            return 4;
        }
        finally
        {
            Console.CancelKeyPress -= onCancel;
        }
    }

    private static async Task<int> RunSfxAsync(
        string[] args,
        TextWriter output,
        TextWriter error)
    {
        var parsed = SfxCommandArguments.Parse(args);
        if (parsed.Action == SfxAction.Help)
        {
            if (parsed.Error is not null)
            {
                await error.WriteLineAsync(parsed.Error).ConfigureAwait(false);
                await error.WriteLineAsync().ConfigureAwait(false);
                await error.WriteLineAsync(Usage).ConfigureAwait(false);
                return 2;
            }

            await output.WriteLineAsync(Usage).ConfigureAwait(false);
            return 0;
        }

        using var host = CreateHost(draftsPath: null, parsed.ProjectsPath);
        using var cancellation = new CancellationTokenSource();
        ConsoleCancelEventHandler onCancel = (_, eventArgs) =>
        {
            eventArgs.Cancel = true;
            cancellation.Cancel();
        };

        Console.CancelKeyPress += onCancel;
        try
        {
            var command = new SfxCommand(
                host.Services.GetRequiredService<IInferenceServiceClient>(),
                host.Services.GetRequiredService<ProjectWorkspaceResolver>(),
                host.Services.GetRequiredService<TimeProvider>());

            return parsed.Action switch
            {
                SfxAction.Add => await command
                    .AddAsync(
                        parsed.ProjectId!,
                        new SoundEffectAsset
                        {
                            Id = parsed.EffectId!,
                            Source = parsed.Source!,
                            Licence = parsed.Licence!,
                            Attribution = parsed.Attribution ?? string.Empty,
                            Tags = parsed.Tags,
                            DurationSeconds = parsed.DurationSeconds,
                            Path = parsed.LibraryPath!,
                        },
                        output,
                        cancellation.Token)
                    .ConfigureAwait(false),
                SfxAction.List => await command
                    .ListAsync(parsed.ProjectId!, output, cancellation.Token)
                    .ConfigureAwait(false),
                SfxAction.Validate => await command
                    .ValidateAsync(
                        parsed.ProjectId!, parsed.Profile, output, cancellation.Token)
                    .ConfigureAwait(false),
                SfxAction.Plan => await command
                    .PlanAsync(
                        parsed.ProjectId!, parsed.OutlineId!, output, cancellation.Token)
                    .ConfigureAwait(false),
                SfxAction.Render => await command
                    .RenderAsync(
                        parsed.ProjectId!,
                        parsed.EpisodeId,
                        parsed.OutlineId!,
                        parsed.PlacementId,
                        parsed.AllPlacements,
                        parsed.Profile,
                        parsed.GenerateMissingEngine,
                        output,
                        cancellation.Token)
                    .ConfigureAwait(false),
                SfxAction.Credits => await command
                    .CreditsAsync(
                        parsed.ProjectId!, parsed.OutlineId!, output, cancellation.Token)
                    .ConfigureAwait(false),
                _ => throw new InvalidOperationException(
                    $"Unhandled sound-effect action {parsed.Action}."),
            };
        }
        catch (OperationCanceledException)
        {
            return 130;
        }
        catch (InvalidDataException exception)
        {
            await error.WriteLineAsync(exception.Message).ConfigureAwait(false);
            return 3;
        }
        catch (InferenceServiceException exception)
        {
            await error.WriteLineAsync(exception.Message).ConfigureAwait(false);
            return 4;
        }
        finally
        {
            Console.CancelKeyPress -= onCancel;
        }
    }

    private static async Task<int> RunQaAsync(
        string[] args,
        TextWriter output,
        TextWriter error)
    {
        var parsed = QaCommandArguments.Parse(args);
        if (parsed.Action == QaAction.Help)
        {
            if (parsed.Error is not null)
            {
                await error.WriteLineAsync(parsed.Error).ConfigureAwait(false);
                await error.WriteLineAsync().ConfigureAwait(false);
                await error.WriteLineAsync(Usage).ConfigureAwait(false);
                return 2;
            }

            await output.WriteLineAsync(Usage).ConfigureAwait(false);
            return 0;
        }

        try
        {
            using var host = CreateHost(parsed.DraftsPath, parsed.ProjectsPath);
            using var cancellation = new CancellationTokenSource();
            ConsoleCancelEventHandler onCancel = (_, eventArgs) =>
            {
                eventArgs.Cancel = true;
                cancellation.Cancel();
            };

            Console.CancelKeyPress += onCancel;
            try
            {
                ProjectWorkspace? workspace = null;
                if (parsed.ProjectId is not null)
                {
                    workspace = await host.Services
                        .GetRequiredService<ProjectWorkspaceResolver>()
                        .ResolveAsync(
                            parsed.ProjectId,
                            episodeId: null,
                            forWriting: false,
                            cancellationToken: cancellation.Token)
                        .ConfigureAwait(false);
                }

                var store = workspace is null
                    ? host.Services.GetRequiredService<DraftStore>()
                    : new DraftStore(
                        new DraftStoreOptions { Directory = workspace.DraftsDirectory },
                        host.Services.GetRequiredService<TimeProvider>());
                var command = host.Services.GetRequiredService<QaCommand>();

                return parsed.Action switch
                {
                    QaAction.Report => await command
                        .ReportAsync(
                            store,
                            parsed.Id!,
                            parsed.SceneId,
                            output,
                            cancellation.Token)
                        .ConfigureAwait(false),
                    QaAction.List => await command
                        .ListAsync(store, parsed.Id!, output, cancellation.Token)
                        .ConfigureAwait(false),
                    QaAction.Judge => await command
                        .JudgeAsync(
                            store,
                            parsed.Id!,
                            parsed.SceneId,
                            new InferenceTarget(
                                parsed.ProviderId,
                                parsed.ModelId,
                                parsed.RequiredLocality,
                                parsed.PreferredLocality,
                                parsed.Objective),
                            output,
                            cancellation.Token)
                        .ConfigureAwait(false),
                    QaAction.Calibrate => await host.Services
                        .GetRequiredService<QaCalibrationCommand>()
                        .ExecuteAsync(
                            store,
                            parsed.MinimumSamples,
                            output,
                            cancellation.Token)
                        .ConfigureAwait(false),
                    QaAction.Rate => await command
                        .RateAsync(
                            store,
                            parsed.Id!,
                            parsed.SceneId,
                            parsed.Score!.Value,
                            parsed.Notes,
                            output,
                            cancellation.Token)
                        .ConfigureAwait(false),
                    QaAction.Review => await host.Services
                        .GetRequiredService<QaReviewCommand>()
                        .ReviewAsync(
                            store,
                            parsed.Id!,
                            parsed.SceneId,
                            parsed.ReviewDecision!.Value,
                            parsed.Reviewer!,
                            parsed.Notes,
                            output,
                            cancellation.Token)
                        .ConfigureAwait(false),
                    QaAction.Status => await host.Services
                        .GetRequiredService<QaReviewCommand>()
                        .StatusAsync(
                            store, parsed.Id!, parsed.SceneId, output, cancellation.Token)
                        .ConfigureAwait(false),
                    QaAction.Gate => await host.Services
                        .GetRequiredService<QaReviewCommand>()
                        .GateAsync(
                            store, parsed.Id!, parsed.SceneId, output, cancellation.Token)
                        .ConfigureAwait(false),
                    QaAction.Continuity => await ExecuteContinuityAsync(
                        host.Services,
                        store,
                        workspace,
                        parsed,
                        output,
                        cancellation.Token)
                        .ConfigureAwait(false),
                    _ => throw new InvalidOperationException(
                        $"Unhandled QA action {parsed.Action}."),
                };
            }
            finally
            {
                Console.CancelKeyPress -= onCancel;
            }
        }
        catch (OperationCanceledException)
        {
            await error.WriteLineAsync("Cancelled.").ConfigureAwait(false);
            return 130;
        }
        catch (InferenceServiceException exception)
        {
            await error.WriteLineAsync(string.Create(
                    CultureInfo.InvariantCulture,
                    $"Inference failed: {exception.Message} "
                    + $"(code={exception.ErrorCode ?? "none"}, status={exception.StatusCode?.ToString() ?? "none"}, "
                    + $"retryable={exception.Retryable})"))
                .ConfigureAwait(false);
            return 4;
        }
        catch (Exception exception) when (exception is HttpRequestException or TimeoutException)
        {
            await error.WriteLineAsync(
                    $"Inference service unavailable: {exception.Message}")
                .ConfigureAwait(false);
            return 4;
        }
        catch (EpisodeRenderException exception)
        {
            await error.WriteLineAsync(exception.Message).ConfigureAwait(false);
            return 4;
        }
        catch (Exception exception) when (
            exception is ArgumentException or IOException or UnauthorizedAccessException
            or JsonException or InvalidDataException or FormatException
            or OverflowException or InvalidCastException or InvalidOperationException)
        {
            await error.WriteLineAsync(
                    $"Cannot run '{args[0]}': {exception.Message}")
                .ConfigureAwait(false);
            return 3;
        }
    }

    private static async Task<int> ExecuteContinuityAsync(
        IServiceProvider services,
        DraftStore store,
        ProjectWorkspace? workspace,
        QaCommandArguments parsed,
        TextWriter output,
        CancellationToken cancellationToken)
    {
        if (workspace is null)
        {
            throw new InvalidDataException(
                "qa continuity needs a project story bible; pass '--project <slug>'.");
        }

        var bible = await services.GetRequiredService<SqliteProjectStore>()
            .LoadStoryBibleAsync(workspace.Project.Project.Id, cancellationToken)
            .ConfigureAwait(false);
        return await services.GetRequiredService<QaContinuityCommand>()
            .ExecuteAsync(
                store,
                parsed.Id!,
                parsed.SceneId,
                bible,
                parsed.UseAi,
                new InferenceTarget(
                                parsed.ProviderId,
                                parsed.ModelId,
                                parsed.RequiredLocality,
                                parsed.PreferredLocality,
                                parsed.Objective),
                output,
                cancellationToken)
            .ConfigureAwait(false);
    }

    private static CharacterRelationshipEdit ToRelationshipEdit(CommandArguments parsed) =>
        new(
            TargetCharacterId: parsed.RelationshipTargetId!,
            Kind: parsed.RelationshipKind!,
            Description: parsed.RelationshipDescription);

    private static CharacterStateEdit ToStateEdit(CommandArguments parsed) => new(
        EpisodeId: parsed.EpisodeId!,
        SceneNumber: parsed.SceneNumber,
        Clothing: parsed.Clothing,
        Injuries: parsed.Injuries,
        TemporaryKnowledge: parsed.TemporaryKnowledge);

    private static CanonFactEdit ToCanonFactEdit(CommandArguments parsed) => new(
        Statement: parsed.CanonStatement!,
        Subject: parsed.CanonSubject!,
        Source: parsed.CanonSource!,
        SupersedesId: parsed.CanonSupersedesId);

    private static LocationEdit ToLocationEdit(CommandArguments parsed) => new(
        Name: parsed.LocationName,
        Description: parsed.LocationDescription,
        Layout: parsed.LocationLayout,
        Atmosphere: parsed.LocationAtmosphere,
        Props: parsed.Props,
        Conditions: parsed.Conditions,
        CharacterIds: parsed.LocationCharacterIds);

    private static CharacterEdit ToCharacterEdit(CommandArguments parsed) => new(
        Name: parsed.CharacterName,
        Appearance: parsed.CharacterAppearance,
        Voice: parsed.CharacterVoice,
        Personality: parsed.CharacterPersonality,
        Background: parsed.CharacterBackground,
        Motivations: parsed.Motivations,
        Knowledge: parsed.Knowledge);
}

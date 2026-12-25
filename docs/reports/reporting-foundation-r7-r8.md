# Reporting foundation R7 and R8: XLSX and DOCX renderers

Date: 2026-12-25

Issues: #1077 (R7, XLSX renderer) and #1075 (R8, DOCX renderer)

Base revision: `eb35c68` (`origin/main` when the batch started)

Status: adapters and focused tests implemented; no database, HTTP, filesystem
path or network access is added to the renderer boundary.

## Delivered adapters

| Format | Renderer id | Renderer version | Library | Locked version |
| --- | --- | --- | --- | --- |
| XLSX | `xlsx.closedxml` | `1.0.0+closedxml.0.105.1` | ClosedXML | 0.105.1 |
| DOCX | `docx.openxml` | `1.0.0+openxml.3.5.1` | DocumentFormat.OpenXml | 3.5.1 |

Both adapters implement `IReportRenderer` for every block kind in
`ReportBlockKinds.All`: heading, paragraph, key-value, metrics, table, image,
page break, lineage and chart. `ReportRendererDefaults` now reports the real
adapter ids and versions for XLSX and DOCX; the PDF slot remains a placeholder
until the R10 owner gate is resolved.

## Validation, safety and limits

- The shared renderer guard validates the template binding, renderer
  capabilities, allowed template blocks, invalid models and unsupported assets
  before writing output.
- Tables use typed column formats from `ReportRenderFormats` with documented
  default tokens. An unsupported token raises
  `report.renderer.invalid-format`.
- Text values that begin with formula characters are written as literal text
  cells, never as formulas; no user value is evaluated by the spreadsheet
  engine. DOCX output writes plain text runs, not field codes or external
  relationships.
- Images must be structurally valid PNG or JPEG files: the PNG signature, IHDR
  and IEND chunks and the JPEG start/end markers are checked. WebP and other
  media types raise `report.renderer.unsupported-media`; invalid or truncated
  images raise `report.renderer.invalid-image`; a missing template logo raises
  `report.renderer.asset-missing`. Images use the declared alt text: DOCX
  drawing properties carry the alt text, and XLSX picture names and drawing
  `descr` attributes carry it.
- Charts render as safe data tables with the visible fallback warning
  `Chart '<title>' rendered as a data table.` Truncated tables show a visible
  truncation note and a warning; silent truncation is not used.
- Renderers apply the existing reporting limits: 5,000 table rows, 50
  sections, 50 table columns, 20 assets, 5 MB per asset and 25 MB output cap.
  The output cap raises `report.limit.exceeded`.
- Renderer failures are wrapped as `report.renderer.failed` without exposing
  source values or paths.

## Determinism (D2)

The same snapshot, model, template and renderer version produces the same
visible content and canonical package descriptor. Both adapters normalize the
OOXML package with `ReportPackageNormalizer`:

- relationship ids are reassigned deterministically (`rId1`, `rId2`, ...)
  sorted by relationship type and target, and the relationship attributes in
  XML parts are rewritten to match;
- the XLSX core-properties part name is normalized from the random
  `*.psmdcp` GUID name to `core.psmdcp` and its relationship target is
  rewritten;
- the package is written as a sorted ZIP with the fixed timestamp
  `metadata.AsOf`.

DOCX core and extended properties are written deterministically from the
metadata (`AsOf` for created and modified timestamps, organization label for
company). XLSX core properties use `AsOf` for created and modified. The render
result descriptor is
`sha256:<canonical-package-digest>;renderer=<id>@<version>`, where the
canonical digest covers sorted entry names and contents and ignores ZIP
timestamps, entry order and compression. The renderer id and version are part
of the descriptor so a library upgrade is visible in stored generation
evidence.

## Template and block behavior

- XLSX: title, subtitle, metadata, headings, paragraphs, key-value rows, metric
  rows, typed tables, captions for images (with embedded picture), horizontal
  page breaks, lineage rows and chart fallback tables. Page orientation, paper
  size and margins are applied. Template header and footer text are written to
  the worksheet page header and footer, with literal `&` escaped (`&&`) so
  template text cannot inject Excel header/footer codes; the logo is placed at
  the top of the report.
- DOCX: styles (Normal and Heading 1-6, base font, primary color), title and
  metadata header, headings, paragraphs, key-value tables, metric rows, data
  tables with header shading, embedded PNG/JPEG images with alt text, page
  breaks, lineage table, chart fallback tables and section page size,
  orientation and margins. Template header and footer text and the logo are
  written to dedicated header/footer parts. No auto-updating fields or
  external relationships are added.

## Tests added

- `dotnet/tests/StoryForge.Tests/ReportingXlsxRendererTests.cs` covers all
  supported blocks, typed cell values and number/date formats, literal
  formula-like text, header/footer `&` escaping, truncation and chart fallback
  warnings, images and picture alt text, page settings and header/footer text,
  golden cell content with an image and page break plus header/footer checks,
  validation errors, capability/version reporting, deterministic canonical
  equivalence and source boundary audit.
- `dotnet/tests/StoryForge.Tests/ReportingDocxRendererTests.cs` covers all
  supported blocks, styles, headers/footers and logo, images and alt text,
  section page settings, golden body content with an image and page break plus
  header/footer checks, validation errors, output cap overflow and
  capability/version reporting.
- `dotnet/tests/StoryForge.Tests/ReportingRendererTestSupport.cs` provides the
  shared fixed-metadata fixture, valid PNG/JPEG bytes, package reading helpers
  and canonical package diffing.

## Dependency and licence evidence

This is engineering licence evidence from restored NuGet `.nuspec` metadata
and the committed lock files, not a legal opinion. The repository allowlist is
in [licence-policy.json](../supply-chain/licence-policy.json); the SBOM and
licence inventory are generated by
[`scripts/generate_supply_chain_evidence.py`](../../scripts/generate_supply_chain_evidence.py)
and cover all locked .NET dependencies.

| Package | Version | Direct/transitive | Declared licence | Source repository | Allowlist result |
| --- | --- | --- | --- | --- | --- |
| ClosedXML | 0.105.1 | Direct | MIT | <https://github.com/ClosedXML/ClosedXML> | Allowed |
| ClosedXML.Parser | 2.0.0 | Transitive | MIT | <https://github.com/ClosedXML/ClosedXML.Parser> | Allowed |
| ExcelNumberFormat | 1.1.0 | Transitive | MIT | NuGet package metadata | Allowed |
| RBush.Signed | 4.0.0 | Transitive | MIT | <https://github.com/viceroypenguin/RBush> | Allowed |
| SixLabors.Fonts | 1.0.0 | Transitive | Apache-2.0 | <https://github.com/SixLabors/Fonts> | Allowed |
| DocumentFormat.OpenXml | 3.5.1 | Direct | MIT | <https://github.com/dotnet/Open-XML-SDK> | Allowed |
| DocumentFormat.OpenXml.Framework | 3.5.1 | Transitive | MIT | <https://github.com/dotnet/Open-XML-SDK> | Allowed |
| System.IO.Packaging | 8.0.1 | Transitive | MIT | <https://github.com/dotnet/runtime> | Allowed |

Lock files updated by restore: `dotnet/src/StoryForge.Reporting/packages.lock.json`,
`dotnet/src/StoryForge.App/packages.lock.json` and
`dotnet/tests/StoryForge.Tests/packages.lock.json`. No new native runtime,
network service or bundled font/asset is added by this batch.

Known limits: WebP images are rejected rather than converted; charts are
rendered as data tables rather than evaluated as charts; image captions are
rendered as visible text above/below the image; XLSX logo placement uses top
report rows because ClosedXML page-header images are not used. These limits are
explicit and covered by warnings or validation errors rather than silent
content loss.

## Related items

- Design: [document and reporting services](../design/document-reporting-services.md)
- PDF renderer decision (R9): [pdf-renderer-decision-2026-12-24.md](pdf-renderer-decision-2026-12-24.md)
- Provenance register: [provenance.md](../provenance.md)
- Supply-chain evidence: [supply-chain README](../supply-chain/README.md)

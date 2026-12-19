# StoryForge UI icon system

This report records the first icon-system change for issue #807. It adds the two supplied forge marks as transparent SVG assets and uses them in the app shell, the sign-in/setup/connect screens, and the browser favicon. Application behavior and navigation do not change.

The artwork comes from the two images supplied on issue #807. It is a provisional forge identity; the final name and brand direction stay with #776.

## Current icon inventory

Before this change the UI had no shared icon set:

- The brand was text only in the header and auth screens.
- The only inline SVG was the pairing QR code from `qrcode.react`.
- The only other images were user artifact previews in `ArtifactPreview`.
- No emoji or text-symbol controls were used as interface icons.

## SVG assets

Both files live in `ui/public/brand/`, have a `640 x 640` viewBox, and have transparent backgrounds. Their gradients, strokes, and glow filters are vector definitions in the SVG. They do not embed raster images.

| File | Variant | Use |
| --- | --- | --- |
| `storyforge-emblem.svg` | Flame outline around a hammer outline | Compact header mark and browser favicon |
| `storyforge-hammer.svg` | Filled holographic hammer | Sign-in, first-run setup, and mobile connect screens |

The glow is a soft blur behind the sharp paths. The emblem uses a yellow-to-pink gradient. The hammer uses separate gradients for the head and handle plus a light edge stroke.

## Shared component and styling

`ui/src/components/BrandMark.tsx` is the shared mark component. `variant` selects `emblem` (default) or `hammer`. An unframed mark uses `size` for its width and height in pixels. Pass `framed="sm" | "lg"` to render the shared `.brand-mark-tile` dark tile around the mark, or use `BrandHeading` to pair the large hammer tile with an auth page `h1`. A mark is decorative by default with `alt=""` and `aria-hidden="true"`. Pass `label` only when the icon carries meaning on its own; that renders an accessible image with that name.

The tile keeps the neon colors readable on the light and dark panel backgrounds and adds a subtle border and shadow. The header uses the small tile; auth screens use the large tile beside the page heading. At 600 px and below the large tile and auth row tighten; the header tile is unchanged.

Integration points:

| Surface | Change |
| --- | --- |
| App header (`Layout`) | Emblem beside the `StoryForge` link text. The link keeps the accessible name `StoryForge`. |
| Sign-in (`LoginPage`) | Large hammer tile beside the `StoryForge` heading. |
| First-run setup (`SetupPage`) | Large hammer tile beside the `First setup` heading. |
| Mobile connect shell (`ConnectPage`) | Large hammer tile beside the `StoryForge` heading. |
| Browser tab (`index.html`, `connect.html`) | SVG favicon set to `/brand/storyforge-emblem.svg`. |

No icon conveys state or meaning without a text label. The marks are decorative in every current placement.

## Verification

- `npx vitest run src/components/BrandMark.test.tsx src/components/Layout.test.tsx src/pages/LoginPage.test.tsx src/pages/SetupPage.test.tsx src/pages/ConnectPage.test.tsx src/styles.test.ts` passed: 6 files, 42 tests.
- `npm test` passed: 47 files, 356 tests.
- `npm run build` and `npm run build:shell` passed.
- The built main app (`ui/dist`) and connect shell (`ui/dist-connect`) were served with temporary mock API responses. Chrome 159.0.8154.108 headless captured representative main-app views at desktop 1280 x 900, tablet 768 x 1024, and mobile 390 x 844 in light and dark color schemes, plus the connect shell at mobile 390 x 844 in dark.
- The header mark and auth mark stayed readable in both themes, the auth tile stayed beside its heading at all three widths, and no captured view had horizontal overflow. Both HTML entry points link the emblem as the SVG favicon, and Vite copied both SVG files to `dist/brand/` and `dist-connect/brand/`.
- No production data, credentials, or full tokens appear in the screenshots below.

Limitations: only Chrome headless was used; zoom, forced colors, screen reader output, browser tab favicon appearance, and physical touch devices were not tested. The #801 baseline in [ui-screenshots.md](ui-screenshots.md) was captured before these marks and was not regenerated. The screenshots here are representative views of the changed surfaces.

## Representative screenshots

| Sign-in desktop light | Sign-in desktop dark |
| --- | --- |
| ![Sign-in desktop light](ui-icons/sign-in-desktop-light.png) | ![Sign-in desktop dark](ui-icons/sign-in-desktop-dark.png) |
| **Header desktop light** | **Header desktop dark** |
| ![Header desktop light](ui-icons/header-desktop-light.png) | ![Header desktop dark](ui-icons/header-desktop-dark.png) |
| **Sign-in tablet dark** | **Header mobile light** |
| ![Sign-in tablet dark](ui-icons/sign-in-tablet-dark.png) | ![Header mobile light](ui-icons/header-mobile-light.png) |
| **Setup mobile light** | **Connect mobile dark** |
| ![Setup mobile light](ui-icons/setup-mobile-light.png) | ![Connect mobile dark](ui-icons/connect-mobile-dark.png) |

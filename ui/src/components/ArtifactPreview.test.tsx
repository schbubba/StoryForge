import { afterEach, describe, expect, it, vi } from 'vitest';
import { render, screen, waitFor } from '@testing-library/react';
import { ArtifactPreview } from './ArtifactPreview';

const baseDetail = {
  artifactId: 'media',
  version: 1,
  artifactType: 'step-output',
  status: 'draft',
  episodeId: null,
  contentHash: 'c'.repeat(64),
  runId: 'run_media',
  stepId: 'render',
  attempt: 1,
  mediaType: 'image/png',
  byteLength: 123,
  createdAt: '2026-12-13T00:00:00Z',
  fileName: 'still.png',
  parents: [],
  children: [],
  contentLink: '/api/artifacts/media/versions/1/content?projectId=project_1',
  diffLink: null,
};

afterEach(() => vi.unstubAllGlobals());

describe('ArtifactPreview', () => {
  it('renders an image viewer from the content link', () => {
    render(<ArtifactPreview detail={baseDetail} />);

    const image = screen.getByRole('img', { name: 'Preview of still.png' });
    expect(image).toHaveAttribute('src', baseDetail.contentLink);
  });

  it('renders an audio player with controls', () => {
    render(
      <ArtifactPreview
        detail={{
          ...baseDetail,
          mediaType: 'audio/mpeg',
          fileName: 'voice.mp3',
        }}
      />,
    );

    const audio = document.querySelector('audio');
    expect(audio).not.toBeNull();
    expect(audio?.controls).toBe(true);
    expect(audio).toHaveAttribute('src', baseDetail.contentLink);
    expect(audio).toHaveAttribute('aria-label', 'Preview of voice.mp3');
  });

  it('parses JSON before limiting a long formatted preview', async () => {
    const longJson = JSON.stringify({ text: 'x'.repeat(200_100) });
    vi.stubGlobal(
      'fetch',
      vi.fn().mockResolvedValue(new Response(longJson, { status: 200 })),
    );

    render(
      <ArtifactPreview
        detail={{
          ...baseDetail,
          mediaType: 'application/json',
          byteLength: longJson.length,
          fileName: 'long.json',
        }}
      />,
    );

    expect(
      await screen.findByText(/formatted characters/i),
    ).toBeInTheDocument();
    expect(
      screen.queryByText(/could not be formatted/i),
    ).not.toBeInTheDocument();
    await waitFor(() => {
      const preview = document.querySelector('pre.artifact-preview');
      expect(preview?.textContent?.startsWith('{\n  "text": "')).toBe(true);
    });
  });

  it('renders a video player with controls', () => {
    render(
      <ArtifactPreview
        detail={{
          ...baseDetail,
          mediaType: 'video/mp4',
          fileName: 'clip.mp4',
        }}
      />,
    );

    const video = document.querySelector('video');
    expect(video).not.toBeNull();
    expect(video?.controls).toBe(true);
    expect(video).toHaveAttribute('src', baseDetail.contentLink);
    expect(video).toHaveAttribute('aria-label', 'Preview of clip.mp4');
  });
});

import { api, type ArtifactFamily, type ArtifactList } from '../api/client';

/** The server pages artifact versions only; uploads do not advance the offset. */
export const artifactVersionCount = (families: ArtifactFamily[]) =>
  families
    .filter((family) => family.artifactType !== 'upload')
    .reduce((sum, family) => sum + family.versions.length, 0);

export const mergeArtifactFamilies = (
  current: ArtifactFamily[],
  next: ArtifactFamily[],
): ArtifactFamily[] => {
  const merged = new Map(
    current.map((family) => [
      family.artifactId,
      { ...family, versions: [...family.versions] },
    ]),
  );
  for (const family of next) {
    const existing = merged.get(family.artifactId);
    if (!existing) {
      merged.set(family.artifactId, {
        ...family,
        versions: [...family.versions],
      });
      continue;
    }
    const known = new Set(existing.versions.map((version) => version.version));
    for (const version of family.versions) {
      if (!known.has(version.version)) {
        existing.versions.push(version);
      }
    }
    existing.versions.sort((left, right) => left.version - right.version);
  }
  return [...merged.values()];
};

export interface ProjectArtifactPages {
  families: ArtifactFamily[];
  firstPage: ArtifactList;
}

/** Load every artifact family page and keep the first page metadata. */
export const loadProjectFamilyPages = async (
  projectId: string,
  pageSize = 200,
): Promise<ProjectArtifactPages> => {
  let families: ArtifactFamily[] = [];
  let firstPage: ArtifactList | null = null;
  let offset = 0;
  for (let page = 0; page < 50; page += 1) {
    const next = await api.listProjectArtifacts(projectId, pageSize, offset);
    if (firstPage === null) {
      firstPage = next;
    }
    families = mergeArtifactFamilies(families, next.families);
    if (!next.hasMore) {
      break;
    }
    const versionCount = artifactVersionCount(next.families);
    if (versionCount <= 0) {
      break;
    }
    offset = next.offset + versionCount;
  }
  return {
    families,
    firstPage: firstPage ?? {
      families: [],
      offset: 0,
      limit: pageSize,
      total: 0,
      hasMore: false,
    },
  };
};

/** Load every artifact family page the server offers. */
export const loadProjectFamilies = async (
  projectId: string,
  pageSize = 200,
): Promise<ArtifactFamily[]> =>
  (await loadProjectFamilyPages(projectId, pageSize)).families;

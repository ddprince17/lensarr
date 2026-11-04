export function episodeLabel(season: number | null, episode: number | null): string {
  const seasonLabel =
    season == null ? 'Season not provided' : season === 0 ? 'Specials' : `Season ${season}`;
  const episodeLabel = episode == null ? 'Episode number not provided' : `Episode ${episode}`;
  return `${seasonLabel} · ${episodeLabel}`;
}

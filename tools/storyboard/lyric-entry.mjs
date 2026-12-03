const firstAppearance = { image: 'SB/watasiha.png', start: 21734, end: 22202 };

export default function ({ sprite }, { cues = [firstAppearance] } = {}) {
  const cue = cues.find(({ image, start }) =>
    image.replaceAll('\\', '/').toLowerCase() === firstAppearance.image.toLowerCase() && start === firstAppearance.start);
  if (!cue) throw new Error('未找到 SB/watasiha.png 在 21734 ms 的出场。');

  // Lift the lyric into its original position within its original time slot.
  const settle = Math.min(cue.start + 160, cue.end);
  sprite(cue.image)
    .move(cue.start, settle, [464, 358], [464, 326], 2)
    .scale(cue.start, settle, 0.85, 1, 2)
    .fade(cue.start, settle, 0, 1)
    .fade(Math.max(settle, cue.end - 90), cue.end, 1, 0);
}


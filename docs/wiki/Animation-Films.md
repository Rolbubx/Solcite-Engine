# Animation films

An **Animation** project renders a video instead of a game. Pick **Animation** in the launcher's **New project**
tab. It has one script, `S_Scene/S_Shared/S_Scripts/S_Source/Sequenceur.cs`, on an invisible **Sequenceur** object.

## Write the film

`Animate(t)` runs once per frame; `t` is seconds into the film.

```csharp
public class Film : Sequencer
{
    public override void Animate(float t)
    {
        Shoot(new Vector3(MathF.Sin(t) * 9f, 3f, MathF.Cos(t) * 9f), new Vector3(0f, 1.2f, 0f), fov: 55f);
        if (Game.Find("Ball") is { } ball) ball.Position = new Vector3(0f, 1f + MathF.Abs(MathF.Sin(t * 3f)), 0f);
    }
}
```

Helpers: `Time`, `Progress`, `FrameCount`, `IsRendering`, `Smooth(t, from, to)`,
`Path(t, (time, position)...)`, `Shoot(position, target, fov)`.

## Render settings

In the Sequenceur object's Inspector:

| Field | Default | Meaning |
|---|---|---|
| `Duration` | 8 | seconds |
| `Fps` | 30 | frames per second |
| `Width`, `Height` | 1920, 1080 | video size |
| `Samples` | 8 | draws averaged per frame |
| `SuperSampling` | 1 | 2 = draw twice as big (slower, cleaner) |
| `Crf` | 14 | quality (0 lossless, bigger is smaller) |
| `Output` | render.mp4 | file in `renders/` |
| `Loop` | true | preview restarts at the end |

## Preview and render

**Play** previews. **Render** draws every frame slowly at full quality. **Esc** cancels.

![The render progress panel](images/render.png)

You need **ffmpeg** (in `SOLCITE_FFMPEG`, next to the editor, or on the PATH). Without it you get PNG frames and
the command to make the video.

```bash
dotnet run --project SolciteEngine -c Editor -- --editor --project Project-Film --render
```

Do not use the real clock or unseeded random numbers, or each render differs. Motion blur does not see motion.

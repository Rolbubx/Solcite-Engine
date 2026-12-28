namespace SolciteEngine.Core;

/// <summary>The group a <see cref="Sound"/> belongs to, each with its own volume (<see cref="Sound.SetBusVolume"/>).</summary>
public enum SoundBus
{
    Effects,
    Music,
    Ambience,
    Voice,
    /// <summary>Clicks and other menu sounds: like music, the room around the player does not change them.</summary>
    Interface,
}

/// <summary>How a spatial sound gets quieter between <see cref="Sound.MinDistance"/> and <see cref="Sound.MaxDistance"/>.</summary>
public enum SoundFalloff
{
    /// <summary>Halves each time the distance doubles, like in the open air, and fades out near the maximum.</summary>
    Natural,
    /// <summary>Evenly, from full volume to silence.</summary>
    Linear,
    /// <summary>Evenly, with soft ends.</summary>
    Smooth,
}

/// <summary>The acoustics of a place (see <see cref="Scripting.SoundZone"/>).</summary>
public enum SoundEnvironment
{
    None,
    Room,
    Hall,
    Cave,
    Forest,
    Underwater,
}

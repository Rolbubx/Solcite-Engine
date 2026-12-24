using OpenTK.Mathematics;
using SolciteEngine.Core;

namespace SolciteEngine.Scripting;

/// <summary>Where new particles appear, around the emitter.</summary>
public enum EmitterShape { Point, Sphere, Box, Cone, Circle }

/// <summary>How particles mix with what is behind them: covering it, or adding light to it (fire, sparks, magic).</summary>
public enum ParticleBlend { Alpha, Additive }

/// <summary>Ready-made settings, see <see cref="ParticleSystem.Apply"/>.</summary>
public enum ParticlePreset { Fire, Smoke, Sparks, Fountain, Snow }

/// <summary>
/// Makes its object an emitter of particles: fire, smoke, sparks, dust, snow, splashes. Particles are born around the
/// object and leave along its local +Y, so rotate it to aim them. They move in the editor too, so every setting shows as
/// you change it. They are simulated on the CPU and drawn in one call per emitter; mirrors and probes do not see them.
/// </summary>
/// <example>
/// <code>
/// // A burst of sparks where a ray hit
/// var sparks = ParticleSystem.Spawn(Scene, ParticlePreset.Sparks, hit.Point);
/// sparks.Loop = false;
/// </code>
/// </example>
public class ParticleSystem : Script
{
    /// <summary>The most particles one emitter can hold.</summary>
    public const int Limit = 20000;

    // ---- emission ---------------------------------------------------------------------------------

    /// <summary>Off: no new particles; those alive finish their life.</summary>
    public bool Emitting = true;
    /// <summary>Particles born per second.</summary>
    public float Rate = 20f;
    /// <summary>Particles born at once at the start of every cycle.</summary>
    public int StartBurst = 0;
    /// <summary>Seconds of one cycle.</summary>
    public float Duration = 5f;
    /// <summary>Start again after <see cref="Duration"/>; off = emit for one cycle only.</summary>
    public bool Loop = true;
    /// <summary>No more are born while this many are alive.</summary>
    public int MaxParticles = 1000;
    /// <summary>Seconds already simulated when it appears, so that it does not start empty.</summary>
    public float Prewarm = 0f;
    /// <summary>Do not draw the object's own model: it only marks where the emitter is.</summary>
    public bool HideObject = false;

    // ---- shape and motion -------------------------------------------------------------------------

    public EmitterShape Shape = EmitterShape.Cone;
    /// <summary>Radius of the sphere, cone or circle, in metres. A box takes the object's scale.</summary>
    public float Radius = 0.2f;
    /// <summary>How far a cone opens, in degrees from its axis.</summary>
    public float ConeAngle = 20f;
    /// <summary>Seconds a particle lives.</summary>
    public float Lifetime = 2f;
    /// <summary>How much lifetime, speed and size differ from one particle to the next, 0..1.</summary>
    public float Randomness = 0.3f;
    /// <summary>Speed at birth, in metres per second.</summary>
    public float Speed = 1f;
    /// <summary>Share of gravity: 1 falls like a stone, below 0 rises like hot air.</summary>
    public float Gravity = 0f;
    /// <summary>Air resistance: how fast particles come to the wind's speed.</summary>
    public float Drag = 0f;
    /// <summary>Speed of the air, in metres per second (felt as much as <see cref="Drag"/> says).</summary>
    public Vector3 Wind = Vector3.Zero;
    /// <summary>Random swirling, in metres per second squared.</summary>
    public float Turbulence = 0f;
    /// <summary>Particles stay with the emitter when it moves, instead of being left behind.</summary>
    public bool FollowEmitter = false;
    /// <summary>Bounce on the terrain and on the height <see cref="FloorHeight"/>.</summary>
    public bool Bounce = false;
    public float FloorHeight = 0f;
    /// <summary>Share of the speed kept by a bounce.</summary>
    public float Bounciness = 0.4f;

    // ---- look -------------------------------------------------------------------------------------

    /// <summary>The image (png / jpg), e.g. <c>Assets/Textures/smoke.png</c>. Empty: a soft round dot.</summary>
    public string Texture = "";
    /// <summary>Pictures across and down a sprite sheet, played once over each particle's life.</summary>
    public int Columns = 1;
    public int Rows = 1;
    public ParticleBlend Blend = ParticleBlend.Alpha;
    public Color4 StartColor = Color4.White;
    public Color4 EndColor = new(1f, 1f, 1f, 0f);
    /// <summary>Above 1 glows (bloom picks it up).</summary>
    public float Brightness = 1f;
    /// <summary>Width at birth and at death, in metres.</summary>
    public float StartSize = 0.2f;
    public float EndSize = 0.4f;
    /// <summary>Degrees turned per second, one way or the other. Above 0 they are also born at any angle.</summary>
    public float Spin = 0f;
    /// <summary>Draws particles out along their motion: seconds of travel added to their length.</summary>
    public float Stretch = 0f;
    /// <summary>Lit by the sky and the sun (smoke, dust); off = their colour as it is (fire, sparks).</summary>
    public bool Lit = false;
    /// <summary>Share of the life spent appearing.</summary>
    public float FadeIn = 0.1f;
    /// <summary>Metres over which a particle fades where it goes into a surface (0 = a hard cut).</summary>
    public float Softness = 0.3f;

    // ---- state ------------------------------------------------------------------------------------

    internal struct Particle
    {
        public Vector3 Position, Velocity;
        public float Age, Life, Size, Angle, Turn, Seed;
    }

    private Particle[] _particles = Array.Empty<Particle>();
    private readonly Random _random = new();
    private int _count;
    private float _time, _owed;
    private bool _started, _burstDue = true;

    /// <summary>Particles alive now.</summary>
    public int Count => _count;

    internal ReadOnlySpan<Particle> Particles => _particles.AsSpan(0, _count);

    /// <summary>A box around the particles, in world space (empty when there are none).</summary>
    internal Aabb Bounds { get; private set; }

    /// <summary>Where particle positions are measured from: the emitter with <see cref="FollowEmitter"/>, else the world.</summary>
    internal Vector3 Origin { get; private set; }

    /// <summary>Removes every particle and starts the cycle again.</summary>
    public void Restart()
    {
        _count = 0;
        _time = _owed = 0f;
        _started = false;
        _burstDue = true;
    }

    /// <summary>Makes <paramref name="count"/> particles at once, whether or not it is emitting.</summary>
    public void Emit(int count)
    {
        var world = Self.Transform.WorldMatrix;
        Origin = FollowEmitter ? world.ExtractTranslation() : Vector3.Zero;
        for (int i = 0; i < count; i++) Birth(world);
    }

    /// <summary>Moves time on by <paramref name="deltaTime"/> seconds.</summary>
    internal void Simulate(float deltaTime, IReadOnlyList<Terrain> terrains)
    {
        if (!_started)
        {
            _started = true;
            for (float left = Math.Min(Prewarm, 30f); left > 0f; left -= 1f / 30f) Step(MathF.Min(left, 1f / 30f), terrains);
        }
        if (deltaTime > 0f) Step(Math.Min(deltaTime, 0.1f), terrains);
    }

    private void Step(float dt, IReadOnlyList<Terrain> terrains)
    {
        var world = Self.Transform.WorldMatrix;
        Origin = FollowEmitter ? world.ExtractTranslation() : Vector3.Zero;

        var min = new Vector3(float.MaxValue);
        var max = new Vector3(float.MinValue);
        float drag = 1f - MathF.Exp(-MathF.Max(Drag, 0f) * dt);
        for (int i = 0; i < _count; i++)
        {
            ref var p = ref _particles[i];
            p.Age += dt;
            if (p.Age >= p.Life)
            {
                p = _particles[--_count];   // the last one takes its place, and is moved next
                i--;
                continue;
            }
            p.Velocity.Y -= 9.81f * Gravity * dt;
            p.Velocity += (Wind - p.Velocity) * drag;
            if (Turbulence != 0f)
            {
                float t = _time * 2f + p.Seed * 40f;
                var q = p.Position * 1.7f;
                p.Velocity += new Vector3(MathF.Sin(q.Y + t), MathF.Sin(q.Z + t * 1.3f), MathF.Sin(q.X + t * 0.7f)) * (Turbulence * dt);
            }
            p.Position += p.Velocity * dt;
            p.Angle += p.Turn * dt;
            if (Bounce) Land(ref p, terrains);
        }

        bool emitting = Emitting && (Loop || _time < Duration);
        if (emitting)
        {
            if (_burstDue) for (int i = 0; i < StartBurst; i++) Birth(world);
            _burstDue = false;
            _owed += MathF.Max(Rate, 0f) * dt;
            for (; _owed >= 1f; _owed -= 1f) Birth(world);
        }
        _time += dt;
        if (Loop && _time >= MathF.Max(Duration, 0.01f))
        {
            _time = 0f;
            _burstDue = true;
        }

        float reach = MathF.Max(StartSize, EndSize) * (1f + Randomness);
        for (int i = 0; i < _count; i++)
        {
            var at = Origin + _particles[i].Position;
            float r = reach + _particles[i].Velocity.Length * Stretch;
            min = Vector3.ComponentMin(min, at - new Vector3(r));
            max = Vector3.ComponentMax(max, at + new Vector3(r));
        }
        Bounds = _count > 0 ? new Aabb(min, max) : default;
    }

    private void Land(ref Particle p, IReadOnlyList<Terrain> terrains)
    {
        var at = Origin + p.Position;
        float ground = FloorHeight;
        foreach (var terrain in terrains)
        {
            var centre = terrain.Object.Position;
            if (MathF.Abs(at.X - centre.X) > terrain.Width * 0.5f || MathF.Abs(at.Z - centre.Z) > terrain.Depth * 0.5f) continue;
            ground = MathF.Max(ground, terrain.GetHeight(at.X, at.Z));
        }
        if (at.Y >= ground || p.Velocity.Y >= 0f) return;
        p.Position.Y += ground - at.Y;
        p.Velocity = new Vector3(p.Velocity.X * 0.7f, -p.Velocity.Y * Bounciness, p.Velocity.Z * 0.7f);
    }

    private float Next() => (float)_random.NextDouble();

    private float Vary(float value) => value * (1f + Randomness * (Next() * 2f - 1f));

    private void Birth(in Matrix4 world)
    {
        int most = Math.Clamp(MaxParticles, 0, Limit);
        if (_count >= most) return;
        if (_particles.Length < most) Array.Resize(ref _particles, most);

        // In the emitter's own space: +Y is the way out
        var around = Next() * MathF.Tau;
        var flat = new Vector3(MathF.Cos(around), 0f, MathF.Sin(around));
        Vector3 offset = Vector3.Zero, direction = Vector3.UnitY;
        switch (Shape)
        {
            case EmitterShape.Sphere:
            {
                float y = Next() * 2f - 1f, ring = MathF.Sqrt(1f - y * y);
                direction = new Vector3(flat.X * ring, y, flat.Z * ring);
                offset = direction * (Radius * MathF.Cbrt(Next()));
                break;
            }
            case EmitterShape.Box:
                offset = new Vector3(Next() - 0.5f, Next() - 0.5f, Next() - 0.5f);   // the object's scale sizes it
                break;
            case EmitterShape.Cone:
            {
                float spread = MathF.Sqrt(Next());
                offset = flat * (Radius * spread);
                float angle = MathHelper.DegreesToRadians(Math.Clamp(ConeAngle, 0f, 180f)) * spread;
                direction = Vector3.UnitY * MathF.Cos(angle) + flat * MathF.Sin(angle);
                break;
            }
            case EmitterShape.Circle:
                offset = flat * (Radius * MathF.Sqrt(Next()));
                break;
        }

        var centre = world.ExtractTranslation();
        // A box is scaled with the object; the other shapes and every speed are in metres
        var rotation = world.ExtractRotation();
        var from = Shape == EmitterShape.Box ? Vector3.TransformPosition(offset, world) : centre + Vector3.Transform(offset, rotation);
        _particles[_count++] = new Particle
        {
            Position = from - Origin,
            Velocity = Vector3.Transform(direction, rotation) * Vary(Speed),
            Life = MathF.Max(Vary(Lifetime), 0.01f),
            Size = Vary(1f),
            Angle = Spin != 0f ? Next() * MathF.Tau : 0f,
            Turn = MathHelper.DegreesToRadians(Spin) * (Next() < 0.5f ? -1f : 1f),
            Seed = Next(),
        };
    }

    /// <summary>Sets every setting that makes the effect of <paramref name="preset"/>.</summary>
    public void Apply(ParticlePreset preset)
    {
        switch (preset)
        {
            case ParticlePreset.Fire:
                (Rate, Lifetime, Speed, Radius, ConeAngle, Gravity, Turbulence) = (60f, 1.1f, 1.1f, 0.22f, 8f, -0.08f, 1.5f);
                (StartSize, EndSize, Spin, Blend, Brightness, Prewarm) = (0.4f, 0.08f, 90f, ParticleBlend.Additive, 2.5f, 1f);
                (StartColor, EndColor) = (new Color4(1f, 0.62f, 0.18f, 0.7f), new Color4(0.7f, 0.08f, 0.02f, 0f));
                break;
            case ParticlePreset.Smoke:
                (Rate, Lifetime, Speed, Radius, ConeAngle, Gravity, Turbulence, Drag) = (12f, 5f, 0.9f, 0.2f, 12f, -0.02f, 0.4f, 0.2f);
                (StartSize, EndSize, Spin, Lit, Prewarm) = (0.4f, 1.8f, 25f, true, 5f);
                (StartColor, EndColor) = (new Color4(0.45f, 0.45f, 0.47f, 0.5f), new Color4(0.6f, 0.6f, 0.62f, 0f));
                break;
            case ParticlePreset.Sparks:
                (Rate, StartBurst, Duration, Lifetime, Speed, Radius, ConeAngle, Gravity) = (30f, 40, 2f, 1.2f, 4.5f, 0.05f, 45f, 1f);
                (StartSize, EndSize, Stretch, Blend, Brightness, Bounce, Softness, FadeIn) = (0.035f, 0.02f, 0.04f, ParticleBlend.Additive, 6f, true, 0f, 0f);
                (StartColor, EndColor) = (new Color4(1f, 0.8f, 0.4f, 1f), new Color4(1f, 0.3f, 0.05f, 0f));
                break;
            case ParticlePreset.Fountain:
                (Rate, Lifetime, Speed, Radius, ConeAngle, Gravity, MaxParticles) = (300f, 1.6f, 6f, 0.05f, 9f, 1f, 1000);
                (StartSize, EndSize, Stretch, Lit, Prewarm) = (0.07f, 0.05f, 0.02f, true, 2f);
                (StartColor, EndColor) = (new Color4(0.75f, 0.85f, 1f, 0.8f), new Color4(0.75f, 0.85f, 1f, 0f));
                break;
            case ParticlePreset.Snow:
                (Shape, Rate, Lifetime, Speed, Gravity, Turbulence, Drag, MaxParticles) = (EmitterShape.Box, 250f, 9f, 0f, 0.1f, 0.6f, 1.2f, 3000);
                (StartSize, EndSize, Lit, Prewarm, FadeIn) = (0.05f, 0.05f, true, 9f, 0.05f);
                (StartColor, EndColor) = (new Color4(1f, 1f, 1f, 0.9f), new Color4(1f, 1f, 1f, 0.6f));
                break;
        }
    }

    /// <summary>A new emitter with a preset at <paramref name="position"/>, added to the scene.</summary>
    public static ParticleSystem Spawn(Scene scene, ParticlePreset preset, Vector3 position)
    {
        var obj = new GameObject(Utils.Primitives.Cube(0.25f), position) { Name = $"{preset} particles" };
        var system = Setup(obj, preset);
        scene.Add(obj);
        return system;
    }

    /// <summary>Turns a fresh object into a marker that emits the preset.</summary>
    internal static ParticleSystem Setup(GameObject obj, ParticlePreset preset)
    {
        obj.Collision = CollisionMode.None;
        obj.CastShadow = false;
        if (preset == ParticlePreset.Snow) obj.Scale = new Vector3(20f, 1f, 20f);
        var system = obj.AddScript<ParticleSystem>();
        system.HideObject = true;
        system.Apply(preset);
        return system;
    }
}

using SolciteEngine.Utils;

/// <summary>The look of an emitter. Custom keeps whatever you set in the Inspector.</summary>
public enum ParticlePreset { Custom, Fire, Smoke, Sparks, Explosion, Magic }

/// <summary>
/// Particles: attach to any object (an empty cube you hide, a torch, a model) and it throws little camera-facing
/// quads from its position. Pick a <see cref="Preset"/> or tune every value in the Inspector. The particles are
/// pooled GameObjects that use the Particle / ParticleSmoke shaders (SolcitePackage_Particles).
/// <code>
/// obj.AddScript(new ParticleEmitter { Preset = ParticlePreset.Fire });
/// ParticleEmitter.Explode(scene, position);                 // one-shot explosion, cleans itself up
/// emitter.Burst(30);                                         // 30 particles right now
/// </code>
/// </summary>
public class ParticleEmitter : Script
{
    public ParticlePreset Preset = ParticlePreset.Custom;

    /// <summary>Particles per second (0 = only <see cref="Burst"/>).</summary>
    public float Rate = 30f;
    /// <summary>Most particles alive at once (the pool size).</summary>
    public int MaxParticles = 200;
    /// <summary>Particles thrown at the start (explosions).</summary>
    public int StartBurst = 0;
    /// <summary>False: emit the start burst and the rate for <see cref="Duration"/> seconds, then stop.</summary>
    public bool Loop = true;
    public float Duration = 2f;
    /// <summary>With Loop off: remove the emitter's object once every particle is gone (for one-shot effects).</summary>
    public bool DestroyWhenDone = false;
    public bool Emitting = true;

    public float Lifetime = 1.5f;
    public float LifetimeRandom = 0.3f;     // +/- fraction
    public float Speed = 2f;
    public float SpeedRandom = 0.4f;        // +/- fraction
    /// <summary>Half-angle of the cone the particles leave in, in degrees (180 = every direction).</summary>
    public float Spread = 20f;
    /// <summary>Emission direction in world space (default up).</summary>
    public Vector3 Direction = Vector3.UnitY;
    /// <summary>Particles start inside a sphere of this radius.</summary>
    public float Radius = 0.1f;
    public Vector3 Gravity = new(0f, 0f, 0f);
    /// <summary>Air resistance: the speed lost per second (0 = none).</summary>
    public float Drag = 0f;

    public float StartSize = 0.3f;
    public float EndSize = 0.05f;
    public Color4 StartColor = new(1f, 0.7f, 0.2f, 1f);
    public Color4 EndColor = new(1f, 0.1f, 0f, 1f);
    public float StartOpacity = 1f;
    public float EndOpacity = 0f;
    /// <summary>The shader: "Particle" (glowing dot) or "ParticleSmoke" (ragged puff).</summary>
    public string ParticleShader = "Particle";
    /// <summary>Strength of the Particle shader's glow.</summary>
    public float Glow = 2f;

    private struct Item
    {
        public GameObject Obj;
        public Vector3 Velocity;
        public float Age, Life;
        public bool Alive;
    }

    private Item[] _pool = Array.Empty<Item>();
    private float _carry, _time;
    private bool _started;

    public override void OnStart()
    {
        if (Preset != ParticlePreset.Custom) Apply(Preset);
        _pool = new Item[Math.Max(1, MaxParticles)];
        _started = true;
        if (StartBurst > 0) Burst(StartBurst);
    }

    public override void OnUpdate(float dt)
    {
        if (!_started || dt <= 0f) return;
        _time += dt;

        bool active = Emitting && (Loop || _time <= Duration);
        if (active && Rate > 0f)
        {
            _carry += Rate * dt;
            int n = (int)_carry;
            _carry -= n;
            Burst(n);
        }

        var camera = Game.Camera.Position;
        int alive = 0;
        for (int i = 0; i < _pool.Length; i++)
        {
            ref var p = ref _pool[i];
            if (!p.Alive) continue;
            p.Age += dt;
            if (p.Age >= p.Life) { Kill(ref p); continue; }
            alive++;

            float t = p.Age / p.Life;
            p.Velocity += Gravity * dt;
            if (Drag > 0f) p.Velocity *= MathF.Max(0f, 1f - Drag * dt);
            p.Obj.Position += p.Velocity * dt;

            float size = Lerp(StartSize, EndSize, t);
            p.Obj.SetScale(size, size, size);
            p.Obj.Color = new Color4(
                Lerp(StartColor.R, EndColor.R, t), Lerp(StartColor.G, EndColor.G, t), Lerp(StartColor.B, EndColor.B, t), 1f);
            p.Obj.Opacity = Math.Clamp(Lerp(StartOpacity, EndOpacity, t), 0f, 1f);
            p.Obj.LookAt(camera);   // the quad always faces the camera
        }

        if (DestroyWhenDone && !Loop && _time > Duration && alive == 0) Self.Destroy();
    }

    public override void OnDestroy()
    {
        for (int i = 0; i < _pool.Length; i++)
        {
            if (_pool[i].Obj != null) _pool[i].Obj.Destroy();
            _pool[i] = default;
        }
    }

    /// <summary>Throws <paramref name="count"/> particles now (fewer if the pool is full).</summary>
    public void Burst(int count)
    {
        for (int emitted = 0, i = 0; emitted < count && i < _pool.Length; i++)
        {
            ref var p = ref _pool[i];
            if (p.Alive) continue;
            Spawn(ref p);
            emitted++;
        }
    }

    private void Spawn(ref Item p)
    {
        if (p.Obj == null)
        {
            p.Obj = new GameObject(Primitives.Quad(1f, 1f)) { Name = "Particle", CullFace = false, CastShadow = false, ReceiveShadow = false };
            p.Obj.Collision = CollisionMode.None;
            p.Obj.SetShader(ParticleShader);
            p.Obj.SetShaderParam("Glow", Glow);
            Scene.Add(p.Obj);
        }

        var axis = Direction.LengthSquared > 1e-6f ? Direction.Normalized() : Vector3.UnitY;
        p.Velocity = RandomInCone(axis, Spread) * Speed * (1f + Game.Random(-SpeedRandom, SpeedRandom));
        p.Life = MathF.Max(0.05f, Lifetime * (1f + Game.Random(-LifetimeRandom, LifetimeRandom)));
        p.Age = 0f;
        p.Alive = true;
        p.Obj.Position = Self.WorldPosition + (Radius > 0f ? Game.RandomPointAround(Vector3.Zero, Radius) : Vector3.Zero);
        p.Obj.Visible = true;
    }

    private static void Kill(ref Item p)
    {
        p.Alive = false;
        if (p.Obj != null) p.Obj.Visible = false;
    }

    private Vector3 RandomInCone(Vector3 axis, float halfAngleDegrees)
    {
        float angle = MathHelper.DegreesToRadians(Math.Clamp(halfAngleDegrees, 0f, 180f));
        float cosA = MathF.Cos(angle);
        float z = Game.Random(cosA, 1f);                 // uniform on the cap of the unit sphere
        float phi = Game.Random(0f, MathF.Tau);
        float r = MathF.Sqrt(MathF.Max(0f, 1f - z * z));
        var local = new Vector3(r * MathF.Cos(phi), r * MathF.Sin(phi), z);
        var up = MathF.Abs(axis.Y) > 0.99f ? Vector3.UnitX : Vector3.UnitY;
        var right = Vector3.Normalize(Vector3.Cross(up, axis));
        var forward = Vector3.Cross(axis, right);
        return right * local.X + forward * local.Y + axis * local.Z;
    }

    private static float Lerp(float a, float b, float t) => a + (b - a) * t;

    /// <summary>A one-shot explosion at <paramref name="position"/>; its object removes itself when the particles are gone.</summary>
    public static GameObject Explode(Scene scene, Vector3 position)
    {
        var holder = new GameObject(Primitives.Quad(0.01f, 0.01f), position) { Name = "Explosion", Visible = false, CastShadow = false };
        holder.Collision = CollisionMode.None;
        scene.Add(holder);
        holder.AddScript(new ParticleEmitter { Preset = ParticlePreset.Explosion });
        return holder;
    }

    private void Apply(ParticlePreset preset)
    {
        switch (preset)
        {
            case ParticlePreset.Fire:
                ParticleShader = "Particle"; Rate = 40f; Lifetime = 1.0f; Speed = 1.2f; Spread = 12f; Radius = 0.12f;
                Gravity = new Vector3(0, 0.8f, 0); Drag = 0.5f; StartSize = 0.35f; EndSize = 0.05f; Glow = 2.5f;
                StartColor = new Color4(1f, 0.75f, 0.25f, 1f); EndColor = new Color4(1f, 0.1f, 0f, 1f); StartOpacity = 1f; EndOpacity = 0f;
                break;
            case ParticlePreset.Smoke:
                ParticleShader = "ParticleSmoke"; Rate = 10f; Lifetime = 4f; Speed = 0.8f; Spread = 15f; Radius = 0.15f;
                Gravity = new Vector3(0, 0.3f, 0); Drag = 0.3f; StartSize = 0.4f; EndSize = 2.0f;
                StartColor = new Color4(0.35f, 0.35f, 0.35f, 1f); EndColor = new Color4(0.6f, 0.6f, 0.6f, 1f); StartOpacity = 0.6f; EndOpacity = 0f;
                break;
            case ParticlePreset.Sparks:
                ParticleShader = "Particle"; Rate = 25f; Lifetime = 1.2f; Speed = 4f; SpeedRandom = 0.6f; Spread = 40f; Radius = 0.05f;
                Gravity = new Vector3(0, -9f, 0); StartSize = 0.07f; EndSize = 0.02f; Glow = 3f;
                StartColor = new Color4(1f, 0.9f, 0.5f, 1f); EndColor = new Color4(1f, 0.4f, 0.05f, 1f); StartOpacity = 1f; EndOpacity = 0.2f;
                break;
            case ParticlePreset.Explosion:
                ParticleShader = "Particle"; Rate = 0f; StartBurst = 60; Loop = false; Duration = 0.1f; DestroyWhenDone = true;
                Lifetime = 1.0f; Speed = 7f; SpeedRandom = 0.5f; Spread = 180f; Radius = 0.2f; Drag = 3f;
                Gravity = new Vector3(0, -1f, 0); StartSize = 0.6f; EndSize = 0.1f; Glow = 3f;
                StartColor = new Color4(1f, 0.85f, 0.4f, 1f); EndColor = new Color4(0.8f, 0.1f, 0f, 1f); StartOpacity = 1f; EndOpacity = 0f;
                break;
            case ParticlePreset.Magic:
                ParticleShader = "Particle"; Rate = 35f; Lifetime = 1.8f; Speed = 0.6f; Spread = 180f; Radius = 0.5f;
                Gravity = new Vector3(0, 0.5f, 0); Drag = 0.4f; StartSize = 0.12f; EndSize = 0.02f; Glow = 4f;
                StartColor = new Color4(0.5f, 0.7f, 1f, 1f); EndColor = new Color4(0.8f, 0.3f, 1f, 1f); StartOpacity = 1f; EndOpacity = 0f;
                break;
        }
    }
}

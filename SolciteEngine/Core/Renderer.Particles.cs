using OpenTK.Graphics.OpenGL4;
using OpenTK.Mathematics;
using SolciteEngine.Scripting;
using SolciteEngine.Utils;

namespace SolciteEngine.Core;

// Drawing the particle emitters (Scripting/ParticleSystem.cs): after everything solid and transparent, blended, tested
// against the depth but leaving it alone. One instanced draw per emitter.
public sealed partial class Renderer
{
    private const int ParticleFloats = 13;   // position and size, colour, stretch and angle, frame

    private Shader? _particles;
    private int _particleArray, _particleBuffer;
    private float[] _particleData = Array.Empty<float>();
    private float[] _particleOrder = Array.Empty<float>();
    private int[] _particleIndex = Array.Empty<int>();
    private readonly List<(float distance, ParticleSystem system)> _emitters = new();

    /// <summary>Particles drawn in the last view.</summary>
    public int ParticlesDrawn { get; private set; }

    private void DrawParticles(Scene scene, Camera camera)
    {
        ParticlesDrawn = 0;
        _emitters.Clear();
        var frustum = new Frustum(camera.ViewMatrix * camera.ProjectionMatrix);
        foreach (var obj in _visible)
            if (obj.Visible && obj.GetScript<ParticleSystem>() is { Enabled: true, Count: > 0 } system &&
                (!FrustumCulling || frustum.Intersects(system.Bounds)))
                _emitters.Add(((system.Bounds.Center - camera.Position).LengthSquared, system));
        if (_emitters.Count == 0) return;
        _emitters.Sort((a, b) => b.distance.CompareTo(a.distance));   // the far ones first

        // A copy of the depth, for particles to fade into what they cross
        _refractionBuffer ??= Framebuffer.CreateColor(_width, _height, 0, true, DepthMode.Texture);
        _sceneBuffer.BlitColorTo(_refractionBuffer);
        _sceneBuffer.Bind();

        _particles ??= Load(_shaderDirectory, "particles");
        if (_particleArray == 0) CreateParticleBuffer();
        _particles.Use();
        _particles.SetMatrix4("uView", camera.ViewMatrix);
        _particles.SetMatrix4("uProjection", camera.ProjectionMatrix);
        _particles.SetVector3("uViewPos", camera.Position);
        _particles.SetFloat("uNear", camera.Near);
        _particles.SetFloat("uFar", camera.Far);
        _particles.SetVector2("uScreenSize", new Vector2(_width, _height));
        SetFogUniforms(_particles, scene);
        _particles.SetInt("uTexture", 0);
        _particles.SetInt("uDepth", 1);
        _refractionBuffer.BindDepthTexture(TextureUnit.Texture1);

        GL.Enable(EnableCap.DepthTest);
        GL.DepthMask(false);
        GL.Disable(EnableCap.CullFace);
        GL.Enable(EnableCap.Blend);
        GL.BindVertexArray(_particleArray);

        var sky = MathUtil.ToLinear(scene.AmbientColor) * scene.AmbientIntensity * scene.AmbientDim;
        var sun = scene.Sun is { IsEmitting: true } s ? s.LightColor * scene.LightDim : Vector3.Zero;
        foreach (var (_, system) in _emitters)
        {
            bool additive = system.Blend == ParticleBlend.Additive;
            // The alpha of the picture (the reflection mask) is left alone
            GL.BlendFuncSeparate(BlendingFactorSrc.SrcAlpha, additive ? BlendingFactorDest.One : BlendingFactorDest.OneMinusSrcAlpha,
                BlendingFactorSrc.Zero, BlendingFactorDest.One);
            int count = FillParticles(system, camera.Position, sorted: !additive);

            bool textured = !string.IsNullOrWhiteSpace(system.Texture);
            if (textured) ShaderTexture(system.Texture).Bind(TextureUnit.Texture0);
            _particles.SetBool("uTextured", textured);
            _particles.SetVector3("uOrigin", system.Origin);
            _particles.SetVector2("uSheet", new Vector2(Math.Max(system.Columns, 1), Math.Max(system.Rows, 1)));
            _particles.SetFloat("uSoftness", system.Softness);
            _particles.SetVector3("uLight", (system.Lit ? sky + sun * 0.4f : Vector3.One) * system.Brightness);

            GL.BindBuffer(BufferTarget.ArrayBuffer, _particleBuffer);
            GL.BufferData(BufferTarget.ArrayBuffer, count * ParticleFloats * sizeof(float), _particleData, BufferUsageHint.StreamDraw);
            GL.DrawArraysInstanced(PrimitiveType.TriangleStrip, 0, 4, count);
            ParticlesDrawn += count;
            SceneryTriangles += count * 2;
            DrawCalls++;
        }

        GL.BindVertexArray(0);
        GL.BindBuffer(BufferTarget.ArrayBuffer, 0);
        GL.Disable(EnableCap.Blend);
        GL.DepthMask(true);
        GL.Enable(EnableCap.CullFace);
        GL.ActiveTexture(TextureUnit.Texture0);
        Lit.Use();   // later passes set uniforms on and draw with the lit shader
    }

    private int FillParticles(ParticleSystem system, Vector3 eye, bool sorted)
    {
        var particles = system.Particles;
        int count = particles.Length;
        if (_particleData.Length < count * ParticleFloats) _particleData = new float[count * ParticleFloats];
        if (_particleOrder.Length < count) (_particleOrder, _particleIndex) = (new float[count], new int[count]);
        for (int i = 0; i < count; i++)
        {
            _particleIndex[i] = i;
            if (sorted) _particleOrder[i] = -(system.Origin + particles[i].Position - eye).LengthSquared;
        }
        if (sorted) Array.Sort(_particleOrder, _particleIndex, 0, count);

        var start = ToLinear(system.StartColor);
        var end = ToLinear(system.EndColor);
        int frames = Math.Max(system.Columns, 1) * Math.Max(system.Rows, 1);
        int at = 0;
        for (int i = 0; i < count; i++)
        {
            ref readonly var p = ref particles[_particleIndex[i]];
            float life = p.Age / p.Life;
            var color = Vector4.Lerp(start, end, life);
            if (system.FadeIn > 0f) color.W *= Math.Min(life / system.FadeIn, 1f);
            var stretch = p.Velocity * system.Stretch;
            _particleData[at++] = p.Position.X;
            _particleData[at++] = p.Position.Y;
            _particleData[at++] = p.Position.Z;
            _particleData[at++] = MathHelper.Lerp(system.StartSize, system.EndSize, life) * p.Size;
            _particleData[at++] = color.X;
            _particleData[at++] = color.Y;
            _particleData[at++] = color.Z;
            _particleData[at++] = color.W;
            _particleData[at++] = stretch.X;
            _particleData[at++] = stretch.Y;
            _particleData[at++] = stretch.Z;
            _particleData[at++] = p.Angle;
            _particleData[at++] = Math.Min((int)(life * frames), frames - 1);
        }
        return count;

        static Vector4 ToLinear(Color4 c) => new(MathUtil.ToLinear(c), c.A);
    }

    private void CreateParticleBuffer()
    {
        _particleArray = GL.GenVertexArray();
        _particleBuffer = GL.GenBuffer();
        GL.BindVertexArray(_particleArray);
        GL.BindBuffer(BufferTarget.ArrayBuffer, _particleBuffer);
        int stride = ParticleFloats * sizeof(float);
        for (int i = 0, offset = 0; i < 4; i++)
        {
            int size = i < 3 ? 4 : 1;
            GL.EnableVertexAttribArray(i);
            GL.VertexAttribPointer(i, size, VertexAttribPointerType.Float, false, stride, offset);
            GL.VertexAttribDivisor(i, 1);
            offset += size * sizeof(float);
        }
        GL.BindVertexArray(0);
    }

    private void DisposeParticles()
    {
        if (_particleArray != 0) GL.DeleteVertexArray(_particleArray);
        if (_particleBuffer != 0) GL.DeleteBuffer(_particleBuffer);
    }
}

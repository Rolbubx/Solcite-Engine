using SolciteEngine.Core;
using SolciteEngine.Gui;
using OpenTK.Mathematics;
using OpenTK.Windowing.Common;

namespace SolciteEngine.UI;

/// <summary>
/// The debug panels: stats, camera, scene hierarchy, inspector, lighting, water and render settings. In a game they
/// are one tabbed window (F2 shows or hides it); the editor docks the same panels into its side bars.
/// </summary>
public sealed class DebugUI : IDisposable
{
    private static readonly string[] Tabs = { "Stats", "Scene", "Inspector", "Lighting", "Water", "Render" };
    private static readonly IconKind[] TabIcons = { IconKind.Gear, IconKind.Cube, IconKind.Select, IconKind.Light, IconKind.Water, IconKind.Camera };

    private readonly Window _window;
    private float _smoothedFrameTime = 1f / 60f;
    private int _tab;

    /// <summary>Hidden by default in a game; F2 shows it.</summary>
    public bool Visible { get => _visible && _window.DebugTools; set => _visible = value; }
    private bool _visible;

    /// <summary>Currently selected object (also set by viewport picking).</summary>
    public GameObject? Selected { get; set; }

    public DebugUI(Window window) => _window = window;

    private Gui.Gui G => _window.Ui.Gui;

    /// <summary>Called every frame in a game (the editor draws the panels itself).</summary>
    public void Draw(float deltaTime)
    {
        _smoothedFrameTime = _smoothedFrameTime * 0.95f + deltaTime * 0.05f;
        if (_window.Editor == null) DrawTriangleReport();   // the editor draws it once it knows where the picture is
        if (!Visible) return;

        var g = G;
        var area = new UiRect(16f, 16f, 380f, MathF.Min(640f, g.DisplaySize.Y - 32f));
        if (g.Begin("Debug", area, WindowFlags.Floating))
        {
            _tab = g.TabBar("debugtabs", Tabs, _tab, TabIcons);
            g.Spacing(4f);
            switch (_tab)
            {
                case 0: DrawStats(); DrawCamera(); break;
                case 1: DrawHierarchy(); break;
                case 2: DrawInspector(); break;
                case 3: DrawLighting(); break;
                case 4: DrawWater(); break;
                default: DrawRender(); DrawVolume(); break;
            }
        }
        g.End();
    }

    /// <summary>The measurements of the TriangleScene view, at the top of the picture.</summary>
    public void DrawTriangleReport()
    {
        if (_window.Renderer.TriangleReport is not { } report) return;
        var g = G;
        var view = _window.Viewport;
        if (g.Begin("##trianglereport", view, WindowFlags.Fixed | WindowFlags.NoBackground | WindowFlags.NoScroll | WindowFlags.ClickThrough))
        {
            float y = view.Y + 12f;
            foreach (string line in report)
            {
                float width = g.MeasureText(line, 13f, FontWeight.Medium) + 24f;
                var chip = new UiRect(view.X + (view.Width - width) * 0.5f, y, width, 26f);
                g.PanelRect(chip, new SkiaSharp.SKColor(20, 20, 20, 200), g.Theme.Rounding, SkiaSharp.SKColors.Transparent);
                g.LabelRect(chip, line, SkiaSharp.SKColors.White, 13f, FontWeight.Medium, TextAlign.Center);
                y += 30f;
            }
        }
        g.End();
    }

    // ---- panels ----------------------------------------------------------------------------------

    /// <summary>Picks a custom shader (a .shader file) for a material and edits its parameters.</summary>
    private void DrawShaderPicker(Material material)
    {
        var g = G;
        var library = _window.Renderer.Custom;
        var names = new List<string> { "(normal)" };
        names.AddRange(library.Shaders.Where(s => !s.IsScreen).Select(s => s.Name).OrderBy(n => n, StringComparer.OrdinalIgnoreCase));

        int index = Math.Max(0, names.FindIndex(n => string.Equals(n, material.CustomShader, StringComparison.OrdinalIgnoreCase)));
        if (g.Combo("Shader", ref index, names)) material.CustomShader = index == 0 ? "" : names[index];

        var shader = library.Get(material.CustomShader);
        if (shader == null)
        {
            if (material.CustomShader.Length > 0) g.TextStatus($"No shader named '{material.CustomShader}'.", error: true);
            return;
        }
        if (shader.Error != null) g.TextStatus(shader.Error, error: true);

        foreach (var param in shader.Params)
        {
            var value = material.ShaderParams.TryGetValue(param.Name, out var own) ? own : param.Default;
            string name = param.Name;
            switch (param.Kind)
            {
                case ShaderParamKind.Float when param.Range is { } range:
                    g.Slider(name, value.X, range.X, range.Y, v => material.SetShaderParam(name, v));
                    break;
                case ShaderParamKind.Float:
                    g.Drag(name, value.X, 0.02f, v => material.SetShaderParam(name, v));
                    break;
                case ShaderParamKind.Bool:
                    g.Check(name, value.X > 0.5f, v => material.SetShaderParam(name, v ? 1f : 0f));
                    break;
                case ShaderParamKind.Color:
                    g.Rgb(name, new Color4(value.X, value.Y, value.Z, 1f), c => material.SetShaderParam(name, c.R, c.G, c.B));
                    break;
                case ShaderParamKind.Vec2:
                {
                    var v2 = new Vector2(value.X, value.Y);
                    if (g.DragVector2(name, ref v2, 0.02f)) material.SetShaderParam(name, v2.X, v2.Y);
                    break;
                }
                case ShaderParamKind.Texture:
                case ShaderParamKind.Lut:
                {
                    string path = material.ShaderTextures.TryGetValue(name, out var chosen) ? chosen : param.DefaultTexture;
                    if (g.InputText(name, ref path, PathHint(param))) material.SetShaderTexture(name, path.Trim());
                    if (path.Length > 0 && !File.Exists(ModelCache.ResolvePath(path))) g.TextStatus(MissingText(param), error: true);
                    break;
                }
                default:
                    g.Drag3(name, new Vector3(value.X, value.Y, value.Z), 0.02f, v => material.SetShaderParam(name, v.X, v.Y, v.Z));
                    break;
            }
        }
    }

    /// <summary>The settings of a material: an object's own, or a material file's.</summary>
    public void DrawMaterialFields(Material material)
    {
        var g = G;
        float roughness = material.Roughness >= 0f ? material.Roughness : MathF.Sqrt(2f / (material.Shininess + 2f));
        float smooth = 1f - roughness;
        float automatic = smooth * smooth * (0.2f + 0.8f * MathF.Max(material.Metallic, 0f));
        g.Rgba("Color", material.Color, v => material.Color = v);
        g.Slider("Opacity", material.Opacity, 0f, 1f, v => material.Opacity = v);
        g.Slider("Metallic", MathF.Max(material.Metallic, 0f), 0f, 1f, v => material.Metallic = v);
        g.Slider("Roughness", roughness, 0f, 1f, v => material.Roughness = v);
        g.Slider("Reflection", material.Reflection >= 0f ? material.Reflection : automatic, 0f, 1f, v => material.Reflection = v);
        g.Rgba("Emissive", material.Emissive, v => material.Emissive = v);
        g.Slider("Emissive power", material.EmissiveIntensity, 0f, 10f, v => material.EmissiveIntensity = v);
        g.Slider("Shininess", material.Shininess, 1f, 256f, v => material.Shininess = v, "0");
        g.Slider("Specular", material.SpecularStrength, 0f, 2f, v => material.SpecularStrength = v);
        var uv = material.UvScale;
        if (g.DragVector2("UV scale", ref uv, 0.05f)) material.UvScale = uv;
        g.Check("Unlit", material.Unlit, v => material.Unlit = v);
        DrawShaderPicker(material);
        if (_window.Editor is { } editor) editor.DrawTexturePicker(material);
        else g.LabelValue("Texture", material.DiffuseMap?.Path is { } p ? Path.GetFileName(p) : "(model default)");
    }

    public void DrawStats()
    {
        var g = G;
        float ms = _smoothedFrameTime * 1000f;
        g.SeparatorText("Performance");
        g.LabelValue("FPS", $"{1000f / MathF.Max(ms, 0.001f):0}");
        g.LabelValue("Frame time", $"{ms:0.00} ms");
        DrawCpuTimes();
        g.LabelValue("Objects drawn", $"{_window.Renderer.ObjectsDrawn}");
        g.LabelValue("Draw calls", $"{_window.Renderer.DrawCalls}");

        var renderer = _window.Renderer;
        g.Check("Instancing", renderer.Instancing, v => renderer.Instancing = v);
        g.LabelValue("Instanced", $"{renderer.ObjectsInstanced}");
        if (GraphicsApi.HasGL43) g.Check("GPU clusters", renderer.GpuClusters, v => renderer.GpuClusters = v);   // off = picked on the CPU
        if (GraphicsApi.HasGL43) g.Check("Cluster occlusion", renderer.ClusterOcclusion, v => renderer.ClusterOcclusion = v);
        if (GraphicsApi.HasGL43) g.Check("Software rasterizer", renderer.SoftwareRaster, v => renderer.SoftwareRaster = v);
        if (GraphicsApi.HasGL43) g.Check("Geometry streaming", renderer.GeometryStreaming, v => renderer.GeometryStreaming = v);
        var prepass = renderer.DepthPrepass;
        if (g.EnumCombo("Depth prepass", ref prepass)) renderer.DepthPrepass = prepass;
        g.LabelValue("Prepass now", renderer.DepthPrepass == DepthPrepassMode.Auto
            ? $"{(renderer.DepthPrepassUsed ? "on" : "off")}  (cutouts cover {renderer.CutoutCover * 100f:0}%)"
            : renderer.DepthPrepassUsed ? "on" : "off");
        g.Check("Level of detail", renderer.LevelOfDetail, v => renderer.LevelOfDetail = v);
        g.Slider("LOD pixel error", renderer.LodPixelError, 0.25f, 8f, v => renderer.LodPixelError = v, "0.##");
        g.LabelValue("Triangles", $"{renderer.TrianglesDrawn}");
        if (GraphicsApi.HasGL43)
        {
            g.LabelValue("In software", $"{renderer.TrianglesInSoftware}");
            var (used, pool) = renderer.GeometryPool;
            g.LabelValue("Geometry pool", $"{used / 1048576f:0.0} / {pool >> 20} MB  ({renderer.GeometryPending} pending)");
        }
        g.SeparatorText("Culling");
        g.Check("Frustum culling", renderer.FrustumCulling, v => renderer.FrustumCulling = v);
        g.Check("Occlusion culling", renderer.OcclusionCulling, v => renderer.OcclusionCulling = v);
        g.LabelValue("Off screen", $"{renderer.ObjectsCulled}");
        g.LabelValue("Hidden behind others", $"{renderer.ObjectsOccluded}");
        g.LabelValue("Occlusion tested", $"{renderer.Occlusion.ObjectsTested}  (margin {renderer.Occlusion.PaddingPixels:0} px)");
        g.LabelValue("Shadow casters skipped", $"{renderer.ShadowCastersCulled}");
        g.LabelValue("Lights with shadows", $"{renderer.ShadowedLights}  ({renderer.ShadowMapsDrawn} maps redrawn)");
        g.Spacing(2f);
        g.TextDim("F1 mouse capture | F2 this window | F5 shaders | RMB look");
    }

    private void DrawCpuTimes()
    {
        var g = G;
        g.LabelValue("CPU: update", $"{_window.UpdateMs:0.0} ms");
        g.LabelValue("CPU: interface", $"{_window.InterfaceMs:0.0} ms");
        g.LabelValue("CPU: 3D view", $"{_window.SceneMs:0.0} ms");
        g.LabelValue("Waiting to present", $"{_window.PresentMs:0.0} ms");
        g.Tooltip("Mostly the graphics card finishing the frame (and vsync, when it is on). Large next to the CPU lines: the card is the limit.");
    }

    public void DrawCamera()
    {
        var g = G;
        var cam = _window.Camera;
        g.SeparatorText("Camera");
        g.Drag3("Position", cam.Position, 0.05f, v => cam.Position = v);
        g.Drag("Yaw", cam.Yaw, 0.2f, v => cam.Yaw = v);
        g.Drag("Pitch", cam.Pitch, 0.2f, v => cam.Pitch = v);
        g.Slider("FOV", cam.Fov, 10f, 100f, v => cam.Fov = v, "0");
        g.Slider("Move speed", cam.MoveSpeed, 1f, 40f, v => cam.MoveSpeed = v, "0.0");
    }

    public void DrawHierarchy()
    {
        var g = G;
        foreach (var root in _window.Scene.Roots.ToArray()) DrawNode(root);
        if (g.Selectable("(nothing)", Selected == null)) Selected = null;
    }

    private void DrawNode(GameObject obj)
    {
        if (obj.EditorOnly) return;
        var g = G;
        bool open = g.TreeNode($"{obj.Name}##{obj.Id}", obj == Selected, out bool clicked, obj.Children.Count == 0,
            obj.Children.Count > 0 ? IconKind.Folder : IconKind.Cube, defaultOpen: true);
        if (clicked) Selected = obj;
        if (!open) return;

        foreach (var child in obj.Children.ToArray()) DrawNode(child);
        g.TreePop();
    }

    public void DrawInspector()
    {
        var g = G;
        var obj = Selected;
        if (obj == null || obj.IsDestroyed)
        {
            Selected = null;
            g.Spacing(10f);
            g.TextDim("Nothing selected.");
            g.TextWrapped("Click an object in the 3D view or pick anything in the Hierarchy: objects, lights, water, sounds, the Volume or the Environment.", dim: true);
            return;
        }

        g.Heading(obj.Name);
        g.TextDim($"Id {obj.Id}");
        g.Input("Name", obj.Name, v => obj.Name = v);
        g.Input("Tag", obj.Tag, v => obj.Tag = v);
        g.Check("Enabled", obj.Enabled, v => obj.Enabled = v);
        g.Check("Visible", obj.Visible, v => obj.Visible = v);

        if (g.CollapsingHeader("Transform##inspector"))
        {
            g.Drag3("Position", obj.Position, 0.05f, v => obj.Position = v);
            g.Drag3("Rotation", obj.EulerAngles, 0.5f, v => obj.EulerAngles = v);
            g.Drag3("Scale", obj.Scale, 0.02f, v => obj.Scale = v);
            g.Drag("Uniform scale", obj.UniformScale, 0.02f, v => obj.UniformScale = v, 0.01f, 100f);
        }

        if (g.CollapsingHeader("Material##inspector"))
        {
            _window.Editor?.DrawMaterialLink(obj);
            DrawMaterialFields(obj.Material);
        }

        if (obj.Model.CanSway)
        {
            if (g.CollapsingHeader("Foliage##inspector"))
            {
                g.Check("Sway in the wind", obj.Foliage != null, v => obj.Foliage = v ? new FoliageSway() : null);
                if (obj.Foliage is { } foliage)
                {
                    g.Slider("Flexibility", foliage.Flexibility, 0f, 3f, v => foliage.Flexibility = v);
                    g.Slider("Leaf flutter", foliage.Flutter, 0f, 3f, v => foliage.Flutter = v);
                    g.TextDim("The wind is set in Environment.");
                }
            }
        }

        if (g.CollapsingHeader("Rendering##inspector"))
        {
            g.Check("Cast shadow", obj.CastShadow, v => obj.CastShadow = v);
            g.Check("Receive shadow", obj.ReceiveShadow, v => obj.ReceiveShadow = v);
            g.Check("Receive decals", obj.ReceiveDecals, v => obj.ReceiveDecals = v);
            g.Check("Cast Reflection", obj.CastReflection, v => obj.CastReflection = v);
            g.Check("Wireframe", obj.Wireframe, v => obj.Wireframe = v);
            g.Check("Cull face", obj.CullFace, v => obj.CullFace = v);
        }

        var b = obj.Bounds;
        if (g.CollapsingHeader("Bounds##inspector"))
        {
            g.LabelValue("Min", $"{b.Min.X:0.00}, {b.Min.Y:0.00}, {b.Min.Z:0.00}");
            g.LabelValue("Max", $"{b.Max.X:0.00}, {b.Max.Y:0.00}, {b.Max.Z:0.00}");
            g.LabelValue("Radius", $"{obj.BoundingSphere.Radius:0.00}");
        }

        _window.Editor?.DrawInspectorExtras(obj);

        g.Spacing();
        if (g.IconTextButton(IconKind.Copy, "Clone", 110f))
        {
            var clone = obj.Clone();
            clone.Translate(1f, 0f, 0f);
            if (obj.Parent != null) obj.Parent.AddChild(clone);
            else _window.Scene.Add(clone);
            Selected = clone;
        }
        g.SameLine();
        if (g.IconTextButton(IconKind.Trash, "Destroy", 110f, ButtonStyle.Danger))
        {
            obj.Destroy();
            Selected = null;
        }
    }

    /// <summary>The debug window's Lighting tab: the environment, the sounds and every light.</summary>
    public void DrawLighting()
    {
        var g = G;
        var scene = _window.Scene;
        DrawEnvironment();

        if (g.CollapsingHeader("Sounds", defaultOpen: false))
        {
            g.PushId("sounds");
            g.TextDim("Drop a .wav, .ogg or .mp3 onto the window to add one.");
            g.Slider("Master volume", Sound.MasterVolume, 0f, 1.5f, v => Sound.MasterVolume = v);
            foreach (var bus in Enum.GetValues<SoundBus>())
                g.Slider($"{bus} volume", Sound.GetBusVolume(bus), 0f, 1.5f, v => Sound.SetBusVolume(bus, v));
            g.Check("3D for headphones (HRTF)", Sound.Headphones, v => Sound.Headphones = v);
            for (int i = 0; i < scene.Sounds.Count; i++)
            {
                var sound = scene.Sounds[i];
                g.PushId(i);
                if (g.CollapsingHeader($"{sound.Name}##sound", defaultOpen: false) && !DrawSoundSettings(sound))
                {
                    g.PopId();
                    break;
                }
                g.PopId();
            }
            if (g.Button("Add empty sound")) scene.Add(new Sound { Name = $"Sound {scene.Sounds.Count + 1}" });
            g.PopId();
        }

        if (g.CollapsingHeader("Performance", defaultOpen: false))
        {
            g.PushId("perf");
            DrawPerformance();
            g.PopId();
        }

        for (int i = 0; i < scene.PointLights.Count; i++)
        {
            var light = scene.PointLights[i];
            g.PushId(i);
            bool open = g.CollapsingHeader($"{light.Name} {i + 1}##light", defaultOpen: false);
            if (open)
            {
                g.Check("Enabled", light.Enabled, v => light.Enabled = v);
                g.Drag3("Position", light.Position, 0.05f, v => light.Position = v);
                LightColorIntensity(light);
                g.Slider("Range", light.Range, 1f, 60f, v => light.Range = v, "0.0");
                g.Check("Cast shadow", light.CastShadow, v => light.CastShadow = v);
                if (g.IconTextButton(IconKind.Trash, "Remove light", 140f, ButtonStyle.Danger))
                {
                    scene.PointLights.RemoveAt(i);
                    g.PopId();
                    break;
                }
            }
            g.PopId();
        }

        for (int i = 0; i < scene.SpotLights.Count; i++)
        {
            var spot = scene.SpotLights[i];
            g.PushId("spot" + i);
            if (!g.CollapsingHeader($"{spot.Name}##spot", defaultOpen: false))
            {
                g.PopId();
                continue;
            }
            g.Check("Enabled", spot.Enabled, v => spot.Enabled = v);
            g.Drag3("Position", spot.Position, 0.05f, v => spot.Position = v);
            g.Drag3("Direction", spot.Direction, 0.01f, v => spot.Direction = v);
            LightColorIntensity(spot);
            g.Slider("Inner angle", spot.InnerAngle, 1f, 80f, v => spot.InnerAngle = v, "0");
            g.Slider("Outer angle", spot.OuterAngle, 1f, 89f, v => spot.OuterAngle = v, "0");
            g.Slider("Range", spot.Range, 1f, 80f, v => spot.Range = v, "0.0");
            g.Check("Cast shadow", spot.CastShadow, v => spot.CastShadow = v);
            g.PopId();
        }
    }

    /// <summary>The scene's environment: ambient light, sun, sky, clouds, rain and fog.</summary>
    public void DrawEnvironment()
    {
        var g = G;
        var scene = _window.Scene;

        if (g.CollapsingHeader("Ambient"))
        {
            // The physical sky would write over an edit at once: editing takes over from it
            var sky = scene.Sun is { AtmosphericLighting: true } ? scene.Skybox?.ActivePhysical : null;
            void TakeOver() { if (sky != null) sky.AutoAmbient = false; }
            if (sky != null)
            {
                g.Check("From the sky", sky.AutoAmbient, v => sky.AutoAmbient = v);
                g.Tooltip("On: the sky sets the ambient light, and it follows the sun. Changing the colour or the intensity turns it off.");
            }
            g.Rgb("Colour", scene.AmbientColor, v => { TakeOver(); scene.AmbientColor = v; });
            g.Slider("Intensity", scene.AmbientIntensity, 0f, 2f, v => { TakeOver(); scene.AmbientIntensity = v; });
        }

        if (g.CollapsingHeader("Sun"))
        {
            g.PushId("sun");
            DrawSun(scene);
            g.PopId();
        }

        if (g.CollapsingHeader("Sky"))
        {
            g.PushId("sky");
            DrawSky(scene);
            g.PopId();
        }

        if (g.CollapsingHeader("Wind"))
        {
            g.PushId("wind");
            var wind = scene.Wind;
            g.Slider("Strength", wind.Strength, 0f, 1.5f, v => wind.Strength = v);
            g.Slider("Speed", wind.Speed, 0f, 6f, v => wind.Speed = v);
            var direction = wind.Direction;
            if (g.DragVector2("Direction (x, z)", ref direction, 0.05f)) wind.Direction = direction;
            g.Slider("Full foliage motion up to (m)", wind.DetailDistance, 0f, 200f, v => wind.DetailDistance = v, "0");
            g.Slider("Foliage still beyond (m)", wind.MaxDistance, 0f, 500f, v => wind.MaxDistance = v, "0");
            g.TextDim("Sways foliage and grass.");
            g.PopId();
        }

        if (g.CollapsingHeader("Rain"))
        {
            g.PushId("rain");
            if (scene.Rain is { } rain)
            {
                g.Check("Enabled", rain.Enabled, v => rain.Enabled = v);
                g.Slider("Intensity", rain.Intensity, 0f, 1f, v => rain.Intensity = v);
                g.Slider("Lasts (s, 0 = forever)", rain.Duration, 0f, 600f, v => rain.Duration = v, "0");
                g.Slider("Pause before it returns (s)", rain.Pause, 0f, 600f, v => rain.Pause = v, "0");
                g.Slider("Fade time (s)", rain.FadeTime, 1f, 60f, v => rain.FadeTime = v, "0");
                g.Slider("Fall speed", rain.Speed, 4f, 30f, v => rain.Speed = v, "0.0");
                g.Slider("Streak length", rain.Length, 0.1f, 2f, v => rain.Length = v);
                g.Slider("Wind slant", rain.Slant, -0.5f, 0.5f, v => rain.Slant = v);
                g.Slider("Brightness", rain.Brightness, 0f, 3f, v => rain.Brightness = v);
                g.Slider("Splashes", rain.Splashes, 0f, 3f, v => rain.Splashes = v);
                g.Slider("Darken", rain.Darken, 0f, 1f, v => rain.Darken = v);
                g.TextDim(rain.Finished ? "The rain is over." : $"Rain time {rain.Elapsed:0} s, intensity now {rain.Amount:0.00}");
                if (g.Button("Restart rain")) rain.Restart();
                if (g.Button("Remove rain")) scene.Rain = null;
            }
            else if (g.Button("Add rain"))
            {
                scene.Rain = new Rain();
            }
            g.Slider("Fog", scene.Fog, 0f, 0.02f, v => scene.Fog = v, "0.0000");
            g.PopId();
        }
    }

    /// <summary>Every setting of one sound. Returns false if the sound was removed from the scene.</summary>
    public bool DrawSoundSettings(Sound sound)
    {
        var g = G;
        g.Input("Name", sound.Name, v => sound.Name = v);
        g.Input("File", sound.File, v => sound.File = v);
        g.Check("Enabled", sound.Enabled, v => sound.Enabled = v);
        g.Slider("Volume", sound.Volume, 0f, 2f, v => sound.Volume = v);
        g.Slider("Pitch", sound.Pitch, 0.25f, 3f, v => sound.Pitch = v);
        int bus = (int)sound.Bus;
        g.Combo("Volume group", ref bus, Enum.GetNames<SoundBus>());
        sound.Bus = (SoundBus)bus;
        g.Slider("Priority", sound.Priority, -10f, 10f, v => sound.Priority = (int)MathF.Round(v), "0");
        for (int i = 0; i < sound.Variations.Count; i++)
        {
            int at = i;
            g.Input($"Variation {i + 1}", sound.Variations[i], v => sound.Variations[at] = v);
        }
        if (g.Button("Add a variation")) sound.Variations.Add("");
        if (sound.Variations.Count > 0)
        {
            g.SameLine();
            if (g.Button("Remove the last one")) sound.Variations.RemoveAt(sound.Variations.Count - 1);
        }
        g.Slider("Random pitch", sound.PitchVariation, 0f, 0.5f, v => sound.PitchVariation = v);
        g.Slider("Random volume", sound.VolumeVariation, 0f, 1f, v => sound.VolumeVariation = v);
        g.Check("Loop", sound.Loop, v => sound.Loop = v);
        g.Check("Play on start", sound.PlayOnStart, v => sound.PlayOnStart = v);
        g.Check("3D (from a place in the world)", sound.Spatial, v => sound.Spatial = v);
        if (sound.Spatial)
        {
            g.Drag3("Position", sound.Position, 0.05f, v => sound.Position = v);
            g.Slider("Full volume within", sound.MinDistance, 0.1f, 50f, v => sound.MinDistance = v, "0.0");
            g.Slider("Silent beyond", sound.MaxDistance, 1f, 300f, v => sound.MaxDistance = v, "0");
            int falloff = (int)sound.Falloff;
            g.Combo("Falloff", ref falloff, Enum.GetNames<SoundFalloff>());
            sound.Falloff = (SoundFalloff)falloff;
            g.Slider("Doppler", sound.Doppler, 0f, 3f, v => sound.Doppler = v);
            g.Check("Muffled behind walls", sound.Occlusion, v => sound.Occlusion = v);
        }
        g.TextDim(sound.Length > 0f ? $"{sound.Length:0.0} s" + (sound.IsPlaying ? $", playing {sound.Time:0.0} s" : "") : "File not found or not readable.");
        if (g.IconTextButton(sound.IsPlaying ? IconKind.Stop : IconKind.Play, sound.IsPlaying ? "Stop" : "Play", 100f))
        {
            if (sound.IsPlaying) sound.Stop(); else sound.Play();
        }
        g.SameLine();
        if (g.IconTextButton(IconKind.Trash, "Remove", 110f, ButtonStyle.Danger))
        {
            _window.Scene.Remove(sound);
            return false;
        }
        return true;
    }

    /// <summary>Quality and speed settings of the renderer.</summary>
    public void DrawPerformance()
    {
        var g = G;
        var renderer = _window.Renderer;
        g.Check("Automatic quality", renderer.AdaptiveQuality, v => renderer.AdaptiveQuality = v);
        g.Slider("Quality (0 best, 3 fastest)", renderer.Quality, 0f, 3f, v => renderer.Quality = (int)MathF.Round(v), "0");
        g.Check("Puddle reflections", renderer.ReflectionsEnabled, v => renderer.ReflectionsEnabled = v);
        g.Check("Dynamic resolution (needs TAA)", renderer.Resolution.Enabled, v => renderer.Resolution.Enabled = v);
        if (renderer.Resolution.Enabled)
            g.TextDim($"scene at {renderer.RenderScale * 100f:0} %, GPU {renderer.Resolution.GpuMilliseconds:0.0} ms of {renderer.Resolution.BudgetMilliseconds:0.0}");
        g.TextDim($"{1f / MathF.Max(renderer.AverageFrameTime, 0.001f):0} fps, {renderer.AverageFrameTime * 1000f:0.0} ms per frame");
        DrawCpuTimes();
    }

    /// <summary>The sun: on/off (light and disc), the disc alone, where it is, its light and shadows; add or remove it.</summary>
    private void DrawSun(Scene scene)
    {
        var g = G;
        if (scene.Sun is not { } sun)
        {
            g.TextDim("This scene has no sun.");
            if (g.IconTextButton(IconKind.Plus, "Add a sun")) scene.Sun = new Sun { TimeOfDay = 15f, Intensity = 2.2f };
            return;
        }

        g.Check("Sun on (light and disc)", sun.Enabled, v => sun.Enabled = v);
        g.Check("Show the disc in the sky", sun.ShowDisc, v => sun.ShowDisc = v);
        g.Check("Follow time of day", sun.AutoPosition, v => sun.AutoPosition = v);
        if (sun.AutoPosition)
        {
            g.Slider("Time of day", sun.TimeOfDay, 0f, 24f, v => sun.TimeOfDay = v, "0.00");
            g.Slider("Time speed", sun.TimeSpeed, 0f, 2f, v => sun.TimeSpeed = v);
            g.Slider("Latitude", sun.Latitude, -90f, 90f, v => sun.Latitude = v, "0");
            g.Slider("Season", sun.Declination, -23.5f, 23.5f, v => sun.Declination = v, "0.0");
            g.Slider("Compass", sun.NorthRotation, -180f, 180f, v => sun.NorthRotation = v, "0");
        }
        else
        {
            g.Drag3("Direction", sun.Direction, 0.01f, v => sun.Direction = v);
        }
        g.TextDim($"Elevation {sun.Elevation:0.0}°, azimuth {sun.Azimuth:0.0}°");

        LightColorIntensity(sun);
        g.Check("Atmospheric colour", sun.AtmosphericLighting, v => sun.AtmosphericLighting = v);
        g.Slider("Disc radius", sun.AngularRadius, 0.1f, 5f, v => sun.AngularRadius = v);
        g.Slider("Disc brightness", sun.DiscBrightness, 0f, 200f, v => sun.DiscBrightness = v, "0");
        g.Check("Cast shadow", sun.CastShadow, v => sun.CastShadow = v);
        g.Slider("Shadow distance", sun.ShadowDistance, 20f, 500f, v => sun.ShadowDistance = v, "0");
        g.Slider("Shadow bias", sun.ShadowBias, 0.0001f, 0.01f, v => sun.ShadowBias = v, "0.0000");
        g.Slider("Shadow softness", sun.ShadowSoftness, 0f, Sun.MaxShadowSoftness, v => sun.ShadowSoftness = v);
        if (g.IconTextButton(IconKind.Trash, "Remove the sun", 0f, ButtonStyle.Danger)) scene.Sun = null;
    }

    private int _skyShaderChoice = -1;

    /// <summary>The sky: physical atmosphere on/off (its settings and clouds), the gradient when it is off, and a sky shader.</summary>
    private void DrawSky(Scene scene)
    {
        var g = G;
        if (scene.Skybox is not { } skybox)
        {
            g.TextDim("This scene has no sky (the clear colour of the Render tab shows).");
            if (g.IconTextButton(IconKind.Plus, "Add the physical sky")) scene.Skybox = new Skybox(new PhysicalSky { Clouds = new CloudLayer() });
            return;
        }

        if (skybox.Physical is { } sky)
        {
            g.Check("Physical sky (atmosphere)", sky.Enabled, v => sky.Enabled = v);
            if (sky.Enabled)
            {
                g.Slider("Brightness", sky.Brightness, 1f, 60f, v => sky.Brightness = v, "0.0");
                g.Slider("Haze", sky.MieCoefficient * 1000f, 2f, 100f, v => sky.MieCoefficient = v / 1000f, "0.0");
                g.Slider("Haze anisotropy", sky.MieAnisotropy, 0f, 0.98f, v => sky.MieAnisotropy = v);
                if (sky.AutoAmbient) g.Slider("Ambient from sky", sky.AmbientScale, 0f, 2f, v => sky.AmbientScale = v);
                g.Check("Stars", sky.Stars, v => sky.Stars = v);
                if (sky.Clouds is { } clouds && g.CollapsingHeader("Clouds", defaultOpen: false))
                {
                    g.PushId("clouds");
                    g.Check("Enabled", clouds.Enabled, v => clouds.Enabled = v);
                    g.Slider("Coverage", clouds.Coverage, 0f, 1f, v => clouds.Coverage = v);
                    g.Slider("Density", clouds.Density, 0.1f, 4f, v => clouds.Density = v);
                    g.Slider("Altitude", clouds.Altitude, -5f, 10000f, v => clouds.Altitude = v, "0");
                    g.Slider("Thickness", clouds.Thickness, 300f, 15000f, v => clouds.Thickness = v, "0");
                    g.Check("Cast shadows", clouds.CastShadows, v => clouds.CastShadows = v);
                    g.Slider("Shadow strength", clouds.ShadowStrength, 0f, 1f, v => clouds.ShadowStrength = v);
                    g.Slider("Wind speed", clouds.WindSpeed, 0f, 200f, v => clouds.WindSpeed = v, "0");
                    g.Slider("Edge detail", clouds.DetailStrength, 0f, 0.95f, v => clouds.DetailStrength = v);
                    g.Slider("Cloud type", clouds.CloudType, 0f, 1f, v => clouds.CloudType = v);
                    g.Slider("Variation", clouds.Variation, 0f, 1f, v => clouds.Variation = v);
                    g.Slider("Evolution", clouds.Evolution, 0f, 10f, v => clouds.Evolution = v, "0.0");
                    g.Slider("Weather size (m)", clouds.WeatherSize, 2000f, 150000f, v => clouds.WeatherSize = v, "0");
                    int seed = clouds.Seed;
                    if (g.DragInt("Seed", ref seed)) clouds.Seed = seed;
                    g.Slider("Sun light", clouds.SunIntensity, 0f, 6f, v => clouds.SunIntensity = v);
                    g.Slider("Ambient light", clouds.AmbientIntensity, 0f, 4f, v => clouds.AmbientIntensity = v);
                    g.Check("Fine detail (slower)", clouds.FineDetail, v => clouds.FineDetail = v);
                    g.Check("Half resolution (temporal)", clouds.HalfResolution, v => clouds.HalfResolution = v);
                    g.PopId();
                }
            }
            else
            {
                g.TextWrapped("The atmosphere is off: the gradient below is drawn, with the sun's disc, and the ambient light is set by hand above.", dim: true);
            }
        }
        else if (skybox.Cubemap != null)
        {
            g.TextDim("A cubemap sky (images from Assets/Skybox).");
        }
        else if (g.IconTextButton(IconKind.Cloud, "Use the physical sky"))
        {
            var physical = new Skybox(new PhysicalSky { Clouds = new CloudLayer() })
            {
                TopColor = skybox.TopColor, HorizonColor = skybox.HorizonColor, BottomColor = skybox.BottomColor,
                CustomShader = skybox.CustomShader,
            };
            skybox.Dispose();
            scene.Skybox = skybox = physical;
        }

        if (skybox.ActivePhysical == null && skybox.Cubemap == null)
        {
            g.Rgb("Top", skybox.TopColor, v => skybox.TopColor = v);
            g.Rgb("Horizon", skybox.HorizonColor, v => skybox.HorizonColor = v);
            g.Rgb("Bottom", skybox.BottomColor, v => skybox.BottomColor = v);
        }

        // A sky shader: a .shader file with a 'sky' block, drawn over (or instead of) the sky above
        g.SeparatorText("Sky shader");
        var library = _window.Renderer.Custom;
        var names = new List<string> { "(none)" };
        names.AddRange(library.Shaders.Where(s => s.IsSky).Select(s => s.Name).OrderBy(n => n, StringComparer.OrdinalIgnoreCase));
        _skyShaderChoice = Math.Max(0, names.FindIndex(n => skybox.CustomShader != null && string.Equals(n, skybox.CustomShader.Name, StringComparison.OrdinalIgnoreCase)));
        if (g.Combo("Shader", ref _skyShaderChoice, names))
            skybox.CustomShader = _skyShaderChoice <= 0 ? null : new ScreenShaderUse(names[_skyShaderChoice]);
        if (names.Count == 1) g.TextWrapped("No sky shaders yet: right-click in the Project panel > Sky shader.", dim: true);

        if (skybox.CustomShader is { } use)
        {
            g.Check("Enabled##skyshader", use.Enabled, v => use.Enabled = v);
            var shader = library.Get(use.Name);
            if (shader is not { IsSky: true }) g.TextStatus($"No sky shader called '{use.Name}' in Shaders/Custom.", error: true);
            else
            {
                if (shader.Error != null) g.TextStatus(shader.Error, error: true);
                foreach (var param in shader.Params) DrawScreenParam(use, param);
                if (g.IconTextButton(IconKind.Refresh, "Default settings"))
                    foreach (var param in shader.Params) use.Reset(param.Name);
            }
        }
    }

    private void LightColorIntensity(Light light)
    {
        var g = G;
        g.Rgb("Colour", light.Color, v => light.Color = v);
        g.Slider("Intensity", light.Intensity, 0f, 10f, v => light.Intensity = v);
    }

    public void DrawWater()
    {
        var g = G;
        if (_window.Scene.Waters.Count == 0)
        {
            g.Spacing(10f);
            g.TextDim("There is no water in this scene.");
            return;
        }

        for (int i = 0; i < _window.Scene.Waters.Count; i++)
        {
            var water = _window.Scene.Waters[i];
            g.PushId(i);
            if (g.CollapsingHeader($"{water.Name} {i + 1}##water")) DrawWaterSettings(water);
            g.PopId();
        }
    }

    /// <summary>Every setting of one body of water: place and size, level of detail, waves, look, reflections, foam.</summary>
    public void DrawWaterSettings(Water water)
    {
        var g = G;
        {
            {
                g.Check("Enabled", water.Enabled, v => water.Enabled = v);

                g.SeparatorText("Place and size");
                g.Drag("Level (Y)", water.Level, 0.02f, v => water.Level = v);
                g.Check("Reach horizon (sea)", water.ReachHorizon, v => water.ReachHorizon = v);
                if (water.ReachHorizon)
                {
                    g.TextDim("A sea around the camera out to the horizon: the rectangle below is not used.");
                }
                else
                {
                    g.Drag("Centre X", water.Position.X, 0.1f, v => water.Position = water.Position with { X = v });
                    g.Drag("Centre Z", water.Position.Z, 0.1f, v => water.Position = water.Position with { Z = v });
                    g.Drag("Width (X)", water.Width, 0.1f, v => water.Width = v, 0.5f, 10000f);
                    g.Drag("Depth (Z)", water.Depth, 0.1f, v => water.Depth = v, 0.5f, 10000f);
                }

                g.SeparatorText("Level of detail");
                g.Slider("Tile size", water.TileSize, 4f, 64f, v => water.TileSize = v, "0");
                g.Slider("Detail", water.Detail, 8f, 128f, v => water.Detail = (int)MathF.Round(v), "0");
                g.Slider("LOD distance", water.LodDistance, 5f, 200f, v => water.LodDistance = v, "0");
                g.TextDim($"{water.Nodes.Count} tile(s) drawn; tiles double in size at every doubling of the LOD distance.");

                g.SeparatorText("Waves");
                g.Slider("Wave height", water.WaveHeight, 0f, 1f, v => water.WaveHeight = v);
                g.Slider("Wave length", water.WaveLength, 0.5f, 30f, v => water.WaveLength = v, "0.0");
                g.Slider("Choppiness", water.Choppiness, 0f, 1f, v => water.Choppiness = v);
                g.Slider("Direction spread", water.DirectionSpread, 0f, 90f, v => water.DirectionSpread = v, "0");
                g.Slider("Speed", water.Speed, 0f, 4f, v => water.Speed = v);
                g.Slider("Ripple strength", water.RippleStrength, 0f, 2f, v => water.RippleStrength = v);
                g.Slider("Small waves", water.SmallWaves, 0f, 3f, v => water.SmallWaves = v);
                g.Slider("Ripple scale", water.RippleScale, 0.05f, 2f, v => water.RippleScale = v);

                g.SeparatorText("Look");
                g.Rgb("Shallow colour", water.ShallowColor, v => water.ShallowColor = v);
                g.Rgb("Deep colour", water.DeepColor, v => water.DeepColor = v);
                g.Drag3("Absorption", water.Absorption, 0.005f, v => water.Absorption = v);
                g.Slider("Depth colour rate", water.DepthColorRate, 0.02f, 2f, v => water.DepthColorRate = v);
                g.Slider("Sun glint", water.SpecularStrength, 0f, 4f, v => water.SpecularStrength = v);
                g.Slider("Glint sharpness", water.Shininess, 10f, 1000f, v => water.Shininess = v, "0");
                g.Slider("Sparkle", water.Sparkle, 0f, 3f, v => water.Sparkle = v);
                g.Slider("Crest light", water.CrestLight, 0f, 3f, v => water.CrestLight = v);

                g.SeparatorText("Reflection / refraction");
                g.Check("Reflections", water.ReflectionEnabled, v => water.ReflectionEnabled = v);
                g.Slider("Reflection size", water.ReflectionScale, 0.25f, 1f, v => water.ReflectionScale = v);
                g.Slider("Distortion", water.ReflectionDistortion, 0f, 0.2f, v => water.ReflectionDistortion = v, "0.000");
                g.Slider("Refraction", water.RefractionStrength, 0f, 0.3f, v => water.RefractionStrength = v, "0.000");
                g.Slider("Fresnel F0", water.FresnelF0, 0f, 0.2f, v => water.FresnelF0 = v, "0.000");

                g.SeparatorText("Foam and shore");
                g.Slider("Foam", water.FoamAmount, 0f, 2f, v => water.FoamAmount = v);
                g.Slider("Shore foam width", water.ShoreFoamWidth, 0.05f, 2f, v => water.ShoreFoamWidth = v);
                g.Slider("Edge softness", water.EdgeSoftness, 0f, 1.5f, v => water.EdgeSoftness = v);
                g.Slider("Edge fade", water.EdgeFade, 0f, 30f, v => water.EdgeFade = v, "0.0");

                g.SeparatorText("Beach (surf)");
                if (g.Button("Beach preset")) water.ApplyBeachPreset();
                g.TextDim("Clear turquoise water, breaking waves, swash and wet sand.");
                g.Slider("Surf height", water.SurfHeight, 0f, 1.5f, v => water.SurfHeight = v);
                g.Slider("Surf period (s)", water.SurfPeriod, 2f, 20f, v => water.SurfPeriod = v, "0.0");
                g.Slider("Surf depth", water.SurfDepth, 0.2f, 5f, v => water.SurfDepth = v);
                g.Slider("Swash height", water.SwashHeight, 0f, 0.5f, v => water.SwashHeight = v, "0.00");
                g.Slider("Underwater depth", water.UnderwaterDepth, 0f, 500f, v => water.UnderwaterDepth = v, "0");
                g.Slider("Wet sand height", water.WetSandHeight, 0f, 1f, v => water.WetSandHeight = v, "0.00");
                g.Slider("Caustics", water.Caustics, 0f, 3f, v => water.Caustics = v);
            }
        }
    }

    /// <summary>The "Main Volume": tone mapping and every post-processing effect with all of its settings.</summary>
    public void DrawVolume()
    {
        var g = G;
        var post = _window.Renderer.Post;
        g.SeparatorText("Tone mapping");
        g.Check("Tone map + gamma", post.Enabled, v => post.Enabled = v);
        g.Slider("Exposure", post.Exposure, 0.1f, 4f, v => post.Exposure = v);
        g.Choose("Operator", post.ToneMap, v => post.ToneMap = v);

        DrawSaail(post.Saail);
        DrawScreenShaders(_window.Scene.Volume);

        g.SeparatorText("Post-processing effects");
        foreach (var effect in post.Effects)
        {
            g.PushId(effect.Name);
            if (g.CollapsingHeader(effect.Name, defaultOpen: true))
            {
                if (effect is Effects.SunRaysEffect rays)
                {
                    // The main choice first: normal (screen-space) sun rays, or volumetric shafts seen in every direction
                    g.Check("Volumetric (seen in every direction)", rays.Volumetric, v => rays.Volumetric = v);
                    g.TextDim(rays.Volumetric ? "Beams in the air, even looking away from the sun." : "Normal sun rays: only while the sun is on screen.");
                    ParameterEditor.Draw(g, effect, nameof(rays.Volumetric));
                }
                else ParameterEditor.Draw(g, effect);
            }
            g.PopId();
        }
    }

    /// <summary>SAAIL, the real-time indirect light.</summary>
    private void DrawSaail(SaailSettings saail)
    {
        var g = G;
        g.SeparatorText("Indirect light (SAAIL)");
        g.Check("SAAIL", saail.Enabled, v => saail.Enabled = v);
        g.Tooltip("Solcite Adaptive Approximate Indirect Lighting: real-time bounced light around the camera. Nothing to bake, no box to place.");
        if (!saail.Enabled) return;
        g.Slider("Intensity##saail", saail.Intensity, 0f, 4f, v => saail.Intensity = v);
        g.Choose("Mode##saail", saail.Mode, v => saail.Mode = v);
        g.Tooltip("Standard: SAAIL. Advanced: ASAIL, whose rays meet the scene's real triangles: finer light, but it takes more of the GPU.");
        g.Choose("Quality##saail", saail.Quality, v => saail.Quality = v);
        g.Slider("Distance (m)##saail", saail.Distance, SaailSettings.MinDistance, 500f, v => saail.Distance = v, "0");
        bool advanced = saail.Mode == SaailMode.Advanced;
        if (_window.Renderer.WhyNoSaailDetail is { } why) g.TextDim(advanced ? $"Advanced: {why}. Standard is used." : $"Detail (light up close): {why}");
        else if (advanced)
        {
            if (!_window.Renderer.AsailActive) g.TextDim(_window.Renderer.TrianglesPending is > 0 and var left ? $"Preparing triangles: {left} mesh(es) to go." : "Preparing triangles.");
            else
            {
                float cost = _window.Renderer.SaailDetailCost;
                g.TextDim($"{_window.Renderer.AsailRays:0.##} ray(s) per point and frame" + (cost > 0f ? $", {cost:0.0} ms." : "."));
            }
        }
        else
        {
            g.Check("Detail (light up close)##saail", saail.Detail, v => saail.Detail = v);
            g.Tooltip("Light and shade where things touch, from short rays that leave every point on screen. Off: the probes alone, which is faster.");
            if (_window.Renderer.SaailDetailCost is > 0f and var cost) g.TextDim($"Detail takes {cost:0.0} ms of each frame.");
        }
        var (total, pending) = _window.Renderer.SaailProbes;
        g.TextDim(pending > 0 ? $"Gathering light: {total - pending} of {total} probes." : $"{total} probes.");
        if (_window.Renderer.SaailFieldPending.Meshes is > 0 and var meshes) g.TextDim($"Measuring distances: {meshes} mesh(es) to go.");
        if (_window.Scene.IrradianceVolumes.Any(v => v.Enabled)) g.TextDim("The scene's irradiance volumes are not used while SAAIL is on.");
    }

    private int _addScreenChoice = -1;

    /// <summary>The scene's screen shaders (PS1, CRT, your own .shader files with a 'screen' block): add, order, tune, remove.</summary>
    private void DrawScreenShaders(PostProfile volume)
    {
        var g = G;
        var library = _window.Renderer.Custom;
        g.SeparatorText("Screen shaders");
        if (volume.ScreenShaders.Count == 0)
            g.TextWrapped("Shaders for the whole picture, run after the effects below: PS1, CRT, or your own (right-click in the Project panel > Screen shader).", dim: true);

        for (int i = 0; i < volume.ScreenShaders.Count; i++)
        {
            var use = volume.ScreenShaders[i];
            g.PushId("screen" + i);
            if (g.CollapsingHeader(use.Name + "##screenshader", defaultOpen: true))
            {
                g.Check("Enabled", use.Enabled, v => use.Enabled = v);
                var shader = library.Get(use.Name);
                if (shader is not { IsScreen: true }) g.TextStatus($"No screen shader called '{use.Name}' in Shaders/Custom.", error: true);
                else
                {
                    if (shader.Error != null) g.TextStatus(shader.Error, error: true);
                    if (shader.VertexSnap > 0f) g.TextDim($"Snaps vertices to a {shader.VertexSnap:0}-row grid.");
                    foreach (var param in shader.Params) DrawScreenParam(use, param);
                }

                if (g.IconButton(IconKind.ArrowUp, "up")) volume.MoveScreenShader(use, -1);
                g.Tooltip("Run earlier");
                g.SameLine();
                if (g.IconButton(IconKind.ArrowDown, "down")) volume.MoveScreenShader(use, 1);
                g.Tooltip("Run later");
                g.SameLine();
                if (g.IconButton(IconKind.Refresh, "reset") && shader != null)
                    foreach (var param in shader.Params) use.Reset(param.Name);
                g.Tooltip("Back to the shader's default settings");
                g.SameLine();
                if (g.IconButton(IconKind.Trash, "remove"))
                {
                    volume.RemoveScreenShader(use);
                    g.PopId();
                    break;
                }
                g.Tooltip("Remove from this scene");
            }
            g.PopId();
        }

        var names = library.Shaders.Where(s => s.IsScreen).Select(s => s.Name).OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToList();
        if (names.Count > 0 && g.Combo("Add screen shader", ref _addScreenChoice, names) && _addScreenChoice >= 0)
        {
            volume.AddScreenShader(names[_addScreenChoice]);
            _addScreenChoice = -1;
        }
    }

    private static string PathHint(ShaderParam param) =>
        param.Kind == ShaderParamKind.Lut ? "Assets/Textures/...cube or .png" : "Assets/Textures/...png";

    private static string MissingText(ShaderParam param) =>
        param.Kind == ShaderParamKind.Lut ? "File not found: no grading." : "File not found: white is used.";

    private void DrawScreenParam(ScreenShaderUse use, ShaderParam param)
    {
        var g = G;
        var value = use.Get(param);
        string name = param.Name;
        switch (param.Kind)
        {
            case ShaderParamKind.Float when param.Range is { } range:
                g.Slider(name, value.X, range.X, range.Y, v => use.Set(name, v));
                break;
            case ShaderParamKind.Float:
                g.Drag(name, value.X, 0.02f, v => use.Set(name, v));
                break;
            case ShaderParamKind.Bool:
                g.Check(name, value.X > 0.5f, v => use.Set(name, v));
                break;
            case ShaderParamKind.Color:
                g.Rgb(name, new Color4(value.X, value.Y, value.Z, 1f), c => use.Set(name, c));
                break;
            case ShaderParamKind.Vec2:
            {
                var v2 = new Vector2(value.X, value.Y);
                if (g.DragVector2(name, ref v2, 0.02f)) use.Set(name, v2);
                break;
            }
            case ShaderParamKind.Texture:
            case ShaderParamKind.Lut:
            {
                string path = use.GetTexture(param);
                if (g.InputText(name, ref path, PathHint(param))) use.SetTexture(name, path.Trim());
                if (path.Length > 0 && !File.Exists(ModelCache.ResolvePath(path))) g.TextStatus(MissingText(param), error: true);
                break;
            }
            default:
                g.Drag3(name, new Vector3(value.X, value.Y, value.Z), 0.02f, v => use.Set(name, v));
                break;
        }
    }

    public void DrawRender()
    {
        var g = G;
        var renderer = _window.Renderer;
        var post = renderer.Post;

        g.SeparatorText("Scene");
        g.Check("Wireframe (all)", renderer.Wireframe, v => renderer.Wireframe = v);
        g.Check("Skybox", renderer.SkyboxEnabled, v => renderer.SkyboxEnabled = v);
        g.Check("Shadows", renderer.ShadowsEnabled, v => renderer.ShadowsEnabled = v);
        g.Rgb("Clear colour", renderer.ClearColor, v => renderer.ClearColor = v);

        g.SeparatorText("Display");
        g.LabelValue("Anti-aliasing", renderer.MsaaSamples > 0 ? $"MSAA {renderer.MsaaSamples}x" : "off");
        bool vsync = _window.VSync != VSyncMode.Off;
        if (g.Toggle("VSync", ref vsync)) _window.VSync = vsync ? VSyncMode.On : VSyncMode.Off;

        g.SeparatorText("Performance");
        DrawPerformance();

        g.Spacing(4f);
        if (g.IconTextButton(IconKind.Refresh, "Reload shaders (F5)")) _window.ReloadShaders();
    }

    public void Dispose() { }
}

using SolciteEngine.Core;
using SolciteEngine.Scripting;
using SolciteEngine.UI;
using OpenTK.Mathematics;

namespace SolciteEngine.Editor.Undo;

/// <summary>
/// What Undo records of a scene: objects (hierarchy, transform, flags, material, scripts), lights, reflection probes,
/// water, sounds, terrains, grass, the environment and the post-processing. Values the engine changes by itself (a
/// running sun clock, drifting clouds, where an attached light is) are left out.
/// </summary>
public static class SceneCapture
{
    public static EditState Scene(Scene scene, PostProcess? post, Func<string, Type?> scriptType)
    {
        var state = new EditState();

        // Terrains first: adding one also puts its object in the scene, which the hierarchy then puts in its place
        state.AddList(scene, "terrains", scene.Terrains, list =>
        {
            scene.Remove(scene.Terrains.ToArray());
            scene.Add(list);
        });

        var objects = new List<(GameObject obj, GameObject? parent)>();
        foreach (var root in scene.Roots) Walk(root, null, objects);
        state.AddList(scene, "objects", objects, list => Arrange(scene, list));

        state.AddList(scene, "points", scene.PointLights, list => Replace(scene.PointLights, list));
        state.AddList(scene, "spots", scene.SpotLights, list => Replace(scene.SpotLights, list));
        state.AddList(scene, "probes", scene.ReflectionProbes, list => Replace(scene.ReflectionProbes, list));
        state.AddList(scene, "volumes", scene.IrradianceVolumes, list => Replace(scene.IrradianceVolumes, list));
        state.AddList(scene, "waters", scene.Waters, list =>
        {
            scene.Remove(scene.Waters.ToArray());
            scene.Add(list);
        });
        state.AddList(scene, "fluids", scene.Fluids, list =>
        {
            scene.Remove(scene.Fluids.ToArray());
            scene.Add(list);
        });
        state.AddList(scene, "sounds", scene.Sounds, list =>
        {
            scene.Remove(scene.Sounds.Except(list).ToArray());
            scene.Add(list);
        });

        foreach (var (obj, _) in objects) Object(state, obj, scriptType);
        foreach (var terrain in scene.Terrains) Terrain(state, terrain);
        foreach (var light in scene.PointLights.Cast<Light>().Concat(scene.SpotLights)) Light(state, light);
        foreach (var probe in scene.ReflectionProbes)
        {
            state.Resources.Add(probe);
            Named(state, probe, probe.Name, v => probe.Name = v);
            Parameters(state, probe);
        }
        foreach (var volume in scene.IrradianceVolumes)
        {
            state.Resources.Add(volume);
            Named(state, volume, volume.Name, v => volume.Name = v);
            Parameters(state, volume);
        }
        foreach (var water in scene.Waters)
        {
            state.Resources.Add(water);
            Named(state, water, water.Name, v => water.Name = v);
            Parameters(state, water);
        }
        foreach (var fluid in scene.Fluids)
        {
            Named(state, fluid, fluid.Name, v => fluid.Name = v);
            state.Add(fluid, "box", (fluid.Position, fluid.Width, fluid.Depth, fluid.CellSize), v => fluid.SetBox(v.Position, v.Width, v.Depth, v.CellSize));
            Parameters(state, fluid, "Position", "Width", "Depth", "CellSize");
            state.AddList(fluid, "sources", fluid.Sources, list => Replace(fluid.Sources, list));
            foreach (var source in fluid.Sources) Parameters(state, source);
            // After the box. Only what someone does to the water is a step, not where it runs by itself
            state.Add(fluid, "water", fluid.CaptureWater(), fluid.RestoreWater);
        }
        foreach (var sound in scene.Sounds)
        {
            Named(state, sound, sound.Name, v => sound.Name = v);
            state.Add(sound, "file", sound.File, v => sound.File = v);
            state.Add(sound, "variations", string.Join('\n', sound.Variations), v =>
            {
                sound.Variations.Clear();
                sound.Variations.AddRange(v.Split('\n', StringSplitOptions.RemoveEmptyEntries));
            });
            state.Add(sound, "follow", sound.Follow, v => sound.Follow = v);
            Parameters(state, sound, sound.Follow != null ? new[] { "Position" } : Array.Empty<string>());
        }

        Environment(state, scene);
        if (post != null) PostProcessing(state, scene, post);
        return state;
    }

    /// <summary>What Undo records of the game UI.</summary>
    public static EditState Ui(UiCanvas canvas)
    {
        var state = new EditState();
        var elements = canvas.Traverse().ToList();
        state.AddList(canvas, "elements", elements.Select(e => (element: e, parent: e.Parent)), list =>
        {
            foreach (var element in canvas.Traverse().Reverse().ToList()) canvas.Remove(element);
            foreach (var (element, parent) in list) canvas.Add(element, parent);
        });
        state.Add(canvas, "scale", canvas.Scale, v => canvas.Scale = v);

        foreach (var e in elements)
        {
            Named(state, e, e.Name, v => e.Name = v);
            state.Add(e, "text", e.Text, v => e.Text = v);
            state.Add(e, "hint", e.Hint, v => e.Hint = v);
            state.Add(e, "image", e.ImagePath, v => e.ImagePath = v);
            state.Add(e, "action", e.Action, v => e.Action = v);
            Parameters(state, e);
            state.AddList(e, "props", e.Props, list => Replace(e.Props, list));
            foreach (var prop in e.Props) Parameters(state, prop);
        }
        return state;
    }

    private static void Walk(GameObject obj, GameObject? parent, List<(GameObject, GameObject?)> into)
    {
        if (obj.EditorOnly || obj.IsDestroyed) return;
        into.Add((obj, parent));
        foreach (var child in obj.Children) Walk(child, obj, into);
    }

    // Takes every object out, then puts them back where they were (their transforms are local, so they do not move)
    private static void Arrange(Scene scene, (GameObject obj, GameObject? parent)[] objects)
    {
        var now = new List<(GameObject obj, GameObject? parent)>();
        foreach (var root in scene.Roots) Walk(root, null, now!);
        for (int i = now.Count - 1; i >= 0; i--)
        {
            var (obj, parent) = now[i];
            if (parent != null) parent.RemoveChild(obj);
            else scene.Remove(obj);
        }
        foreach (var (obj, parent) in objects)
        {
            if (obj.IsDestroyed || parent is { IsDestroyed: true }) continue;   // destroyed by a script: gone for good
            if (parent != null) parent.AddChild(obj);
            else scene.Add(obj);
        }
    }

    private static void Object(EditState state, GameObject o, Func<string, Type?> scriptType)
    {
        state.Resources.Add(o);
        Named(state, o, o.Name, v => o.Name = v);
        state.Add(o, "tag", o.Tag, v => o.Tag = v);
        state.Add(o, "prefab", o.PrefabName, v => o.PrefabName = v);
        state.Add(o, "position", o.Position, v => o.Position = v);
        state.Add(o, "rotation", o.Rotation, v => o.Rotation = v);
        state.Add(o, "scale", o.Scale, v => o.Scale = v);
        state.Add(o, "enabled", o.Enabled, v => o.Enabled = v);
        state.Add(o, "visible", o.Visible, v => o.Visible = v);
        state.Add(o, "castShadow", o.CastShadow, v => o.CastShadow = v);
        state.Add(o, "receiveShadow", o.ReceiveShadow, v => o.ReceiveShadow = v);
        state.Add(o, "receiveDecals", o.ReceiveDecals, v => o.ReceiveDecals = v);
        state.Add(o, "castReflection", o.CastReflection, v => o.CastReflection = v);
        state.Add(o, "wireframe", o.Wireframe, v => o.Wireframe = v);
        state.Add(o, "cullFace", o.CullFace, v => o.CullFace = v);
        state.Add(o, "collision", o.OwnCollision, v => o.Collision = v);
        state.Add(o, "collisionShape", o.IsCollisionShape, v => o.IsCollisionShape = v);
        state.Add(o, "keepCollision", o.KeepCollision, v => o.KeepCollision = v);

        state.Add(o, "foliage", o.Foliage, v => o.Foliage = v);
        if (o.Foliage is { } foliage) Parameters(state, foliage);

        var material = o.Material;
        state.Add(o, "material", material, o.SetMaterial);
        Parameters(state, material);
        state.Add(material, "asset", material.Asset, v => material.Asset = v);
        state.Add(material, "diffuse", material.DiffuseMap, v => material.DiffuseMap = v);
        state.Add(material, "specular", material.SpecularMap, v => material.SpecularMap = v);
        state.Add(material, "normal", material.NormalMap, v => material.NormalMap = v);
        state.Add(material, "metallicRoughness", material.MetallicRoughnessMap, v => material.MetallicRoughnessMap = v);
        state.Add(material, "occlusion", material.OcclusionMap, v => material.OcclusionMap = v);
        state.Add(material, "emissive", material.EmissiveMap, v => material.EmissiveMap = v);
        state.Add(material, "shader", material.CustomShader, v => material.CustomShader = v);
        state.AddList(material, "shaderParams", material.ShaderParams.Select(p => (p.Key, p.Value)), list =>
        {
            foreach (var name in material.ShaderParams.Keys.ToList()) material.ClearShaderParam(name);
            foreach (var (name, v) in list) material.SetShaderParam(name, v.X, v.Y, v.Z);
        });
        state.AddList(material, "shaderTextures", material.ShaderTextures.Select(p => (p.Key, p.Value)), list =>
        {
            foreach (var name in material.ShaderTextures.Keys.ToList()) material.ClearShaderTexture(name);
            foreach (var (name, path) in list) material.SetShaderTexture(name, path);
        });

        // By type name, not instance: scripts are remade by a recompile and by Stop
        state.AddList(o, "scripts", o.Scripts.Select(s => s.GetType().FullName!), types => ReplaceScripts(o, types, scriptType));
        for (int i = 0; i < o.Scripts.Count; i++)
        {
            int index = i;
            var script = o.Scripts[i];
            foreach (var p in ParameterAccess.Describe(script))
                state.Add(o, $"script{index}.{p.Name}", p.Value, v =>
                {
                    if (index < o.Scripts.Count) ParameterAccess.TrySet(o.Scripts[index], p.Name, v ?? "");
                });
        }
    }

    private static void ReplaceScripts(GameObject o, string[] types, Func<string, Type?> scriptType)
    {
        var old = o.Scripts.ToList();
        foreach (var script in old) o.RemoveScript(script);
        foreach (var name in types)
        {
            var kept = old.FirstOrDefault(s => s.GetType().FullName == name);
            if (kept != null && !kept.Started)
            {
                old.Remove(kept);
                o.AddScript(kept);
            }
            else if (scriptType(name) is { } type) o.AddScript(type);
            else Utils.Log.Warn($"Undo: the script '{name}' no longer exists, so it was not put back on '{o.Name}'.");
        }
    }

    private static void Terrain(EditState state, Terrain terrain)
    {
        state.Resources.Add(terrain);
        var layers = System.Text.Json.JsonSerializer.Serialize(terrain.Layers);
        state.Add(terrain, "layers", layers, v => terrain.SetLayers(System.Text.Json.JsonSerializer.Deserialize<TerrainLayer[]>(v)!));
        state.Add(terrain, "textures", new EditState.Blob(Convert.ToBase64String(terrain.WeightBytes() ?? Array.Empty<byte>())),
            v => terrain.ImportWeights(Convert.FromBase64String(v.Text)));
        state.Add(terrain, "heights", new EditState.Blob(terrain.ExportHeights()), v => terrain.Import(v.Text));
        state.Add(terrain, "colors", new EditState.Blob(terrain.ExportColors()), v => terrain.Import(terrain.ExportHeights(), v.Text));
    }

    private static void Light(EditState state, Light light)
    {
        Named(state, light, light.Name, v => light.Name = v);
        state.Add(light, "follow", light.Follow, v => light.Follow = v);
        // An attached light's place (and a spot's direction) come from the object it follows
        Parameters(state, light, light.Follow != null ? new[] { "Position", "Direction" } : Array.Empty<string>());
    }

    private static void Environment(EditState state, Scene scene)
    {
        var sun = scene.Sun;
        var physical = scene.Skybox?.Physical;
        bool skyLit = physical is { Enabled: true } && sun is { AtmosphericLighting: true };

        var skip = new List<string> { "Simulate", "ShowCollisionShapes" };
        if (skyLit) skip.AddRange(new[] { "AmbientColor", "AmbientIntensity" });   // set by the sky
        Parameters(state, scene, skip.ToArray());

        state.Add(scene, "sun", sun, v => scene.Sun = v);
        if (sun != null)
        {
            var sunSkip = new List<string> { "ShadowCenter", "FollowOffset" };
            if (sun.AutoPosition) sunSkip.Add("Direction");
            if (sun.TimeSpeed != 0f) sunSkip.AddRange(new[] { "TimeOfDay", "Direction" });
            Parameters(state, sun, sunSkip.ToArray());
        }

        state.Add(scene, "rain", scene.Rain, v => scene.Rain = v);
        if (scene.Rain is { } rain) Parameters(state, rain);

        if (scene.Skybox is { } skybox)
        {
            Parameters(state, skybox);
            state.Add(skybox, "shader", skybox.CustomShader, v => skybox.CustomShader = v);
            if (skybox.CustomShader is { } use) ScreenShader(state, use);
        }
        if (physical != null)
        {
            Parameters(state, physical);
            state.Add(physical, "clouds", physical.Clouds, v => physical.Clouds = v);
            if (physical.Clouds is { } clouds) Parameters(state, clouds, "Storminess");
        }

        Parameters(state, scene.Wind);

        state.Add(scene, "grass", scene.Grass, v => scene.Grass = v);
        if (scene.Grass is { } grass)
        {
            foreach (var p in ParameterAccess.Describe(grass))
                state.Add(grass, "." + p.Name, p.Value, p.Name == nameof(GrassLayer.UseSceneWind)
                    ? v => p.TrySet(v)
                    : v => grass.KeepWindSource(() => p.TrySet(v)));
            state.Add(grass, "blades", new EditState.Blob(grass.Export()), v =>
            {
                grass.Clear();
                if (v.Text.Length > 0) grass.Import(v.Text);
            });
        }
    }

    private static void PostProcessing(EditState state, Scene scene, PostProcess post)
    {
        foreach (var (effect, parameter, value) in PostProfile.Capture(post).Values)
            state.Add(post, $"{effect}.{parameter}", value, v => post.Set(effect, parameter, v));

        var volume = scene.Volume;
        state.AddList(volume, "screenShaders", volume.ScreenShaders, volume.SetScreenShaders);
        foreach (var use in volume.ScreenShaders) ScreenShader(state, use);
    }

    private static void ScreenShader(EditState state, ScreenShaderUse use)
    {
        state.Add(use, "enabled", use.Enabled, v => use.Enabled = v);
        state.AddList(use, "values", use.Values.Select(p => (p.Key, p.Value)), list =>
        {
            foreach (var name in use.Values.Keys.ToList()) use.Reset(name);
            foreach (var (name, value) in list) use.Set(name, value);
        });
        state.AddList(use, "textures", use.Textures.Select(p => (p.Key, p.Value)), list =>
        {
            foreach (var (name, path) in list) use.SetTexture(name, path);
        });
    }

    private static void Named(EditState state, object target, string name, Action<string> write) => state.Add(target, "name", name, write);

    private static void Parameters(EditState state, object target, params string[] skip)
    {
        foreach (var p in ParameterAccess.Describe(target))
            if (!skip.Contains(p.Name)) state.Add(target, "." + p.Name, p.Value, v => p.TrySet(v));
    }

    private static void Replace<T>(List<T> list, T[] items)
    {
        list.Clear();
        list.AddRange(items);
    }
}

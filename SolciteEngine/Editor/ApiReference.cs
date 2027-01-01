using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using OpenTK.Mathematics;
using OpenTK.Windowing.GraphicsLibraryFramework;
using SolciteEngine.Core;
using SolciteEngine.Scripting;
using SolciteEngine.UI;

namespace SolciteEngine.Editor;

/// <summary>One line of the API reference: a property, method or field of a scripting type, with its description.</summary>
/// <param name="Uses">How often the name appears in the project's scripts; the members are listed most used first.</param>
/// <param name="Example">A short example from the member's XML doc, or empty.</param>
public sealed record ApiMember(string Signature, string Summary, string Example, int Uses);

/// <summary>One type of the scripting API with its members, filed under a topic such as Physics or Input.</summary>
/// <param name="Example">The example of the type's XML doc, or empty.</param>
public sealed record ApiType(string Name, string Summary, string Topic, string Example, IReadOnlyList<ApiMember> Members);

/// <summary>
/// The C# scripting API as a searchable list for the editor. Every public type a script can use is listed: the types of the
/// namespaces <c>_Usings.cs</c> imports (Core, Scripting, UI, Player.Data, OpenTK maths) and <c>Core.Physics</c>, found by
/// reflection, so a new public type appears here without being registered. Descriptions come from the XML comments
/// (SolciteEngine.xml, written next to the executable by the build).
/// </summary>
public sealed class ApiReference
{
    /// <summary>The namespaces a script can reach: the ones the shared usings import, and the physics namespace.</summary>
    private static readonly string[] ScriptNamespaces =
    {
        "SolciteEngine.Core", "SolciteEngine.Core.Physics", "SolciteEngine.Core.Fluid", "SolciteEngine.Scripting", "SolciteEngine.UI",
        "SolciteEngine.Player.Data", "OpenTK.Mathematics",
    };

    /// <summary>Types a script reaches through an alias in the shared usings (<c>Keys</c>, <c>MouseButton</c>).</summary>
    private static readonly Type[] AliasedTypes = { typeof(Keys), typeof(MouseButton) };

    /// <summary>The order of the topics in the tab.</summary>
    private static readonly string[] TopicOrder =
    {
        "Basics", "Physics", "Input", "Animation", "Lights", "Audio", "UI", "Navigation", "Rendering", "Save", "Maths", "Engine",
    };

    /// <summary>Topic of the types whose namespace does not decide it.</summary>
    private static readonly Dictionary<string, string> TopicByName = new()
    {
        ["Script"] = "Basics", ["Game"] = "Basics", ["GameObject"] = "Basics", ["Transform"] = "Basics", ["Scene"] = "Basics",
        ["SceneManager"] = "Basics", ["GameTimer"] = "Basics", ["Prefab"] = "Basics", ["PrefabData"] = "Basics",
        ["PrefabObject"] = "Basics", ["PrefabScript"] = "Basics", ["Sequencer"] = "Basics", ["Window"] = "Basics",

        ["Rigidbody"] = "Physics", ["PhysicsJoint"] = "Physics", ["HingeJoint"] = "Physics", ["BallJoint"] = "Physics",
        ["FixedJoint"] = "Physics", ["SpringJoint"] = "Physics", ["RaycastHit"] = "Physics", ["PhysicsHit"] = "Physics",
        ["PhysicsWorld"] = "Physics", ["ForceMode"] = "Physics", ["CollisionMode"] = "Physics", ["MoveResult"] = "Physics",

        ["Keys"] = "Input", ["MouseButton"] = "Input", ["KeyAction"] = "Input", ["InputAction"] = "Input", ["InputActions"] = "Input",
        ["InputActionKind"] = "Input", ["InputBinding"] = "Input", ["InputSlot"] = "Input", ["InputPart"] = "Input", ["InputStick"] = "Input",
        ["InputDevice"] = "Input",

        ["Animator"] = "Animation", ["AnimationClip"] = "Animation", ["NodeTrack"] = "Animation", ["Skeleton"] = "Animation",
        ["SkeletonPose"] = "Animation", ["MeshSkin"] = "Animation", ["VertexSkin"] = "Animation",

        ["Light"] = "Lights", ["PointLight"] = "Lights", ["SpotLight"] = "Lights", ["Sun"] = "Lights",
        ["ReflectionProbe"] = "Lights", ["IrradianceVolume"] = "Lights",

        ["Sound"] = "Audio", ["AudioClip"] = "Audio", ["SoundZone"] = "Audio", ["SoundBus"] = "Audio", ["SoundFalloff"] = "Audio", ["SoundEnvironment"] = "Audio",

        ["UiCanvas"] = "UI", ["UiElement"] = "UI", ["UiKind"] = "UI", ["UiShape"] = "UI", ["UiAnchor"] = "UI", ["UiProp"] = "UI",
        ["CornerProp"] = "UI", ["GradientProp"] = "UI", ["Frame"] = "UI", ["TextLabel"] = "UI", ["TextButton"] = "UI",
        ["Image"] = "UI", ["ImageButton"] = "UI", ["BasicObject"] = "UI", ["DebugUI"] = "UI",

        ["NavMesh"] = "Navigation", ["NavMeshAgent"] = "Navigation", ["NavMeshSurface"] = "Navigation",
        ["NavMeshSettings"] = "Navigation", ["NavPath"] = "Navigation", ["NavPathStatus"] = "Navigation",

        ["Camera"] = "Rendering", ["Material"] = "Rendering", ["Texture"] = "Rendering", ["Mesh"] = "Rendering",
        ["Model"] = "Rendering", ["Shader"] = "Rendering", ["Water"] = "Rendering", ["CloudLayer"] = "Rendering",
        ["Rain"] = "Rendering", ["Decal"] = "Rendering", ["Puddle"] = "Rendering", ["Skybox"] = "Rendering",
        ["Terrain"] = "Rendering", ["PhysicalSky"] = "Rendering", ["PostProcess"] = "Rendering", ["PostEffect"] = "Rendering",
        ["Wind"] = "Rendering", ["FoliageSway"] = "Rendering", ["Cubemap"] = "Rendering",

        ["SaveData"] = "Save", ["SaveDataException"] = "Save", ["SaveIgnoreAttribute"] = "Save",
    };

    /// <summary>Words a scripter types that name a member under another name. Searching a key also searches its values.</summary>
    private static readonly Dictionary<string, string[]> Synonyms = new(StringComparer.OrdinalIgnoreCase)
    {
        ["push"] = new[] { "AddForce", "AddImpulse", "impulse", "force" },
        ["shove"] = new[] { "AddForce", "AddImpulse" },
        ["controller"] = new[] { "Gamepad", "joystick", "pad" },
        ["joystick"] = new[] { "Gamepad" },
        ["gamepad"] = new[] { "joystick", "pad" },
        ["rebind"] = new[] { "InputAction", "InputActions" },
        ["jump"] = new[] { "AddForce", "AddImpulse", "velocity" },
        ["move"] = new[] { "Translate", "MoveAndSlide" },
        ["spin"] = new[] { "AngularVelocity", "Rotate" },
        ["sound"] = new[] { "Audio", "Play" },
        ["music"] = new[] { "Sound", "Play" },
        ["light"] = new[] { "PointLight", "SpotLight", "Sun" },
        ["walk"] = new[] { "Animator", "NavMeshAgent" },
        ["navigate"] = new[] { "NavMeshAgent", "SetDestination" },
        ["hit"] = new[] { "RaycastHit", "Raycast" },
    };

    private static readonly Regex Identifier = new(@"\b[A-Za-z_]\w*\b", RegexOptions.Compiled);
    private static readonly Regex LineComment = new(@"//[^\n]*", RegexOptions.Compiled);

    private readonly List<ApiType> _types = new();

    /// <param name="scriptsFolder">The project's scripts; their identifiers rank the members. Null or missing: declaration order.</param>
    public ApiReference(string? scriptsFolder = null)
    {
        var docs = LoadDocs(out var examples);
        var uses = CountIdentifiers(scriptsFolder);
        foreach (var type in ScriptTypes()) _types.Add(Describe(type, docs, examples, uses));

        _types.Sort((a, b) =>
        {
            int byTopic = TopicRank(a.Topic).CompareTo(TopicRank(b.Topic));
            if (byTopic != 0) return byTopic;
            return uses.GetValueOrDefault(b.Name).CompareTo(uses.GetValueOrDefault(a.Name));
        });
    }

    /// <summary>Every type of the tab, in topic order.</summary>
    public IReadOnlyList<ApiType> All => _types;

    /// <summary>
    /// The public types a script can use: exported, non-nested types of <see cref="ScriptNamespaces"/> in the engine and in
    /// OpenTK maths, plus <see cref="AliasedTypes"/>.
    /// </summary>
    public static IReadOnlyList<Type> ScriptTypes()
    {
        var assemblies = new[] { typeof(Script).Assembly, typeof(Vector3).Assembly };
        var types = assemblies
            .SelectMany(a => a.GetExportedTypes())
            .Where(t => t.Namespace is { } ns && ScriptNamespaces.Contains(ns) && !t.IsNested && !t.Name.StartsWith('<'))
            .Concat(AliasedTypes)
            .Distinct()
            .OrderBy(t => t.Namespace, StringComparer.Ordinal)
            .ThenBy(t => t.Name, StringComparer.Ordinal)
            .ToList();
        return types;
    }

    /// <summary>
    /// Types that have a member (or a name, or a description) matching <paramref name="filter"/> or one of its synonyms,
    /// with only the matching members.
    /// </summary>
    public IEnumerable<ApiType> Search(string filter)
    {
        if (string.IsNullOrWhiteSpace(filter))
        {
            foreach (var type in _types) yield return type;
            yield break;
        }

        var terms = Terms(filter).ToList();
        foreach (var type in _types)
        {
            bool typeMatches = terms.Any(t => Contains(type.Name, t) || Contains(type.Summary, t));
            var members = type.Members
                .Where(m => typeMatches || terms.Any(t => Contains(m.Signature, t) || Contains(m.Summary, t)))
                .ToList();
            if (members.Count > 0) yield return type with { Members = members };
        }
    }

    /// <summary>
    /// The filter itself, then the synonyms of the keys it names: an equal word, or a prefix of at least three letters on
    /// either side ("pus" and "controllers" both find their keys).
    /// </summary>
    private static IEnumerable<string> Terms(string filter)
    {
        string query = filter.Trim();
        yield return query;
        foreach (var (key, values) in Synonyms)
        {
            bool named = key.Equals(query, StringComparison.OrdinalIgnoreCase)
                || (query.Length >= 3 && key.StartsWith(query, StringComparison.OrdinalIgnoreCase))
                || (key.Length >= 3 && query.StartsWith(key, StringComparison.OrdinalIgnoreCase));
            if (!named) continue;
            foreach (var value in values) yield return value;
        }
    }

    private static bool Contains(string text, string filter) => text.Contains(filter, StringComparison.OrdinalIgnoreCase);

    private static int TopicRank(string topic)
    {
        int rank = Array.IndexOf(TopicOrder, topic);
        return rank < 0 ? TopicOrder.Length : rank;
    }

    private static string TopicOf(Type type)
    {
        if (TopicByName.TryGetValue(type.Name, out var topic)) return topic;
        return type.Namespace switch
        {
            "SolciteEngine.UI" => "UI",
            "SolciteEngine.Player.Data" => "Save",
            "SolciteEngine.Core.Physics" or "SolciteEngine.Core.Fluid" => "Physics",
            "OpenTK.Mathematics" => "Maths",
            _ => "Engine",
        };
    }

    // ---- reflection + xml docs -------------------------------------------------------------------

    private static ApiType Describe(Type type, Dictionary<string, string> docs, Dictionary<string, string> examples, Dictionary<string, int> uses)
    {
        const BindingFlags flags = BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;
        var members = new List<ApiMember>();

        ApiMember Member(string signature, string name, string key) =>
            new(signature, Doc(docs, key), Doc(examples, key), uses.GetValueOrDefault(name));

        foreach (var constructor in type.GetConstructors(BindingFlags.Public | BindingFlags.Instance))
            members.Add(Member($"new {type.Name}({Parameters(constructor)})", type.Name, "M:" + type.FullName + ".#ctor"));

        foreach (var property in type.GetProperties(flags).OrderBy(p => p.Name))
        {
            if (property.GetIndexParameters().Length > 0) continue;
            bool set = property.GetSetMethod() != null;
            string stat = (property.GetGetMethod() ?? property.GetSetMethod())!.IsStatic ? "static " : "";
            members.Add(Member($"{stat}{TypeName(property.PropertyType)} {property.Name} {{ get;{(set ? " set;" : "")} }}",
                property.Name, "P:" + type.FullName + "." + property.Name));
        }

        foreach (var field in type.GetFields(flags).OrderBy(f => f.Name))
            members.Add(Member($"{(field.IsStatic ? "static " : "")}{TypeName(field.FieldType)} {field.Name}",
                field.Name, "F:" + type.FullName + "." + field.Name));

        foreach (var method in type.GetMethods(flags).Where(m => !m.IsSpecialName).OrderBy(m => m.Name))
            members.Add(Member($"{(method.IsStatic ? "static " : "")}{TypeName(method.ReturnType)} {method.Name}({Parameters(method)})",
                method.Name, "M:" + type.FullName + "." + method.Name));

        // Most used first; members used equally keep their alphabetical order from above.
        var ordered = members.OrderByDescending(m => m.Uses).ToList();
        return new ApiType(type.Name, Doc(docs, "T:" + type.FullName), TopicOf(type), Doc(examples, "T:" + type.FullName), ordered);
    }

    private static string Parameters(MethodBase method) =>
        string.Join(", ", method.GetParameters().Select(p =>
            $"{TypeName(p.ParameterType)} {p.Name}" + (p.HasDefaultValue ? $" = {DefaultValue(p.DefaultValue, p.ParameterType)}" : "")));

    /// <summary>A struct parameter defaulting to <c>default</c> has no reflected value: it reads as <c>default</c>, not <c>null</c>.</summary>
    private static string DefaultValue(object? value, Type type) => value switch
    {
        null when type.IsValueType && Nullable.GetUnderlyingType(type) == null => "default",
        null => "null",
        string s => $"\"{s}\"",
        bool b => b ? "true" : "false",
        float f => f.ToString(System.Globalization.CultureInfo.InvariantCulture) + "f",
        _ => Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture) ?? "",
    };

    private static string TypeName(Type type)
    {
        if (type == typeof(void)) return "void";
        if (type == typeof(float)) return "float";
        if (type == typeof(int)) return "int";
        if (type == typeof(bool)) return "bool";
        if (type == typeof(string)) return "string";
        if (type == typeof(double)) return "double";
        if (type == typeof(object)) return "object";
        if (type.IsByRef) return TypeName(type.GetElementType()!);
        var underlying = Nullable.GetUnderlyingType(type);
        if (underlying != null) return TypeName(underlying) + "?";
        if (type.IsArray) return TypeName(type.GetElementType()!) + "[]";
        if (!type.IsGenericType) return type.Name;

        var sb = new StringBuilder(type.Name[..type.Name.IndexOf('`')]);
        sb.Append('<').Append(string.Join(", ", type.GetGenericArguments().Select(TypeName))).Append('>');
        return sb.ToString();
    }

    private static string Doc(Dictionary<string, string> docs, string key) => docs.TryGetValue(key, out var text) ? text : "";

    /// <summary>
    /// The text of an XML doc element with its inline tags replaced by what they point to: <c>&lt;see cref="Rigidbody"/&gt;</c>
    /// becomes <c>Rigidbody</c>, <c>&lt;paramref name="offset"/&gt;</c> becomes <c>offset</c>, <c>&lt;c&gt;x&lt;/c&gt;</c> becomes <c>x</c>.
    /// </summary>
    private static string DocText(XElement element)
    {
        var sb = new StringBuilder();
        foreach (var node in element.Nodes())
        {
            switch (node)
            {
                case XText text:
                    sb.Append(text.Value);
                    break;
                case XElement tag when tag.Name.LocalName is "see" or "seealso":
                    sb.Append(CrefName(tag.Attribute("cref")?.Value ?? tag.Attribute("langword")?.Value ?? tag.Value));
                    break;
                case XElement tag when tag.Name.LocalName is "paramref" or "typeparamref":
                    sb.Append(tag.Attribute("name")?.Value ?? "");
                    break;
                case XElement tag:
                    sb.Append(DocText(tag));
                    break;
            }
        }
        return sb.ToString();
    }

    /// <summary>"M:SolciteEngine.Scripting.Rigidbody.AddForce(Vector3,ForceMode)" becomes "Rigidbody.AddForce".</summary>
    private static string CrefName(string cref)
    {
        int colon = cref.IndexOf(':');
        string name = colon >= 0 && colon <= 2 ? cref[(colon + 1)..] : cref;
        int paren = name.IndexOf('(');
        if (paren >= 0) name = name[..paren];
        int tick = name.IndexOf('`');
        if (tick >= 0) name = name[..tick];
        var parts = name.Split('.');
        return parts.Length > 2 ? string.Join('.', parts[^2..]) : name;
    }

    /// <summary>
    /// Reads SolciteEngine.xml: the descriptions, and the <c>&lt;example&gt;</c> code of the members that have one. Methods are
    /// keyed without their parameter list, so every overload shows the first description found for that name.
    /// </summary>
    private static Dictionary<string, string> LoadDocs(out Dictionary<string, string> examples)
    {
        var docs = new Dictionary<string, string>();
        examples = new Dictionary<string, string>();
        try
        {
            string path = Path.Combine(AppContext.BaseDirectory, "SolciteEngine.xml");
            if (!File.Exists(path)) return docs;

            foreach (var member in XDocument.Load(path).Descendants("member"))
            {
                string? name = member.Attribute("name")?.Value;
                if (name == null) continue;

                int paren = name.IndexOf('(');
                string key = paren >= 0 ? name[..paren] : name;

                if (member.Element("summary") is { } summary)
                {
                    string text = string.Join(' ', DocText(summary).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
                    docs.TryAdd(key, text);
                }

                if (member.Element("example")?.Element("code")?.Value is { } code && code.Trim().Length > 0)
                    examples.TryAdd(key, Dedent(code));
            }
        }
        catch (Exception e) when (e is IOException or System.Xml.XmlException)
        {
            Utils.Log.Warn($"API descriptions not loaded: {e.Message}");
        }
        return docs;
    }

    /// <summary>Removes the blank lines around an example and the indentation they share.</summary>
    private static string Dedent(string code)
    {
        var lines = code.Replace("\r", "").Split('\n').Select(l => l.TrimEnd()).ToList();
        while (lines.Count > 0 && lines[0].Trim().Length == 0) lines.RemoveAt(0);
        while (lines.Count > 0 && lines[^1].Trim().Length == 0) lines.RemoveAt(lines.Count - 1);
        int indent = lines.Where(l => l.Trim().Length > 0).Min(l => l.Length - l.TrimStart().Length);
        return string.Join('\n', lines.Select(l => l.Length >= indent ? l[indent..] : l.TrimStart()));
    }

    /// <summary>How often each identifier appears in the project's scripts, comments left out.</summary>
    private static Dictionary<string, int> CountIdentifiers(string? scriptsFolder)
    {
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        if (scriptsFolder == null || !Directory.Exists(scriptsFolder)) return counts;

        foreach (var file in Directory.EnumerateFiles(scriptsFolder, "*.cs", SearchOption.AllDirectories))
        {
            string text;
            try { text = File.ReadAllText(file); }
            catch (IOException) { continue; }

            foreach (Match match in Identifier.Matches(LineComment.Replace(text, "")))
                counts[match.Value] = counts.GetValueOrDefault(match.Value) + 1;
        }
        return counts;
    }
}

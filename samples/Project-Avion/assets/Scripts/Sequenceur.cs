using SolciteEngine.Utils;

/// <summary>
/// Cinématique « L'avion et le coucher de soleil » : un avion de ligne (construit en formes de base) vole vers le nord,
/// monte dans une couche de nuages, en ressort au-dessus, puis le soleil se couche.
/// Play prévisualise, Render dessine chaque image lentement et écrit renders/avion.mp4.
/// </summary>
public class Sequenceur : Sequencer
{
    private GameObject _plane = null!;
    private CloudLayer? _clouds;
    private Sun? _sun;

    public Sequenceur()
    {
        Duration = 18f;
        Fps = 24;
        Width = 1280;
        Height = 720;
        Samples = 4;
        Output = "avion.mp4";
    }

    public override void OnStart()
    {
        base.OnStart();

        // Un ciel vide : on enlève le sol et les objets de démonstration.
        foreach (var name in new[] { "Ground", "Ball", "Crate", "Ring" }) Game.Find(name)?.Destroy();

        _sun = Game.Sun;
        _clouds = Scene.Skybox?.Physical?.Clouds;
        if (_clouds != null)
        {
            _clouds.Altitude = 1300f;     // la couche de nuages : de 1300 à 2300 m
            _clouds.Thickness = 1000f;
            _clouds.Density = 1f;
            _clouds.WindSpeed = 6f;
        }
        if (_sun != null) _sun.TimeOfDay = 18.2f;

        // (pour tester un plan sans jouer ce qui précède : AVION_T0=7 dans l'environnement)
        if (float.TryParse(Environment.GetEnvironmentVariable("AVION_T0"), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float t0)) Seek(t0);

        _plane = BuildPlane();
        Scene.Add(_plane);
    }

    // ---- L'avion : +Z est le nez, +Y le dessus ----------------------------------------------------------------

    private GameObject BuildPlane()
    {
        var root = new GameObject(Primitives.Cube(0.1f), Vector3.Zero) { Name = "Avion", Visible = false, CastShadow = false };

        var white = new Color4(0.93f, 0.94f, 0.96f, 1f);
        var grey = new Color4(0.62f, 0.65f, 0.7f, 1f);
        var dark = new Color4(0.12f, 0.13f, 0.16f, 1f);
        var blue = new Color4(0.08f, 0.22f, 0.55f, 1f);
        var red = new Color4(0.85f, 0.12f, 0.1f, 1f);
        var quarter = Quaternion.FromAxisAngle(Vector3.UnitX, MathF.PI / 2f);

        GameObject Part(string name, Mesh mesh, Vector3 position, Color4 colour, Vector3? scale = null, Quaternion? rotation = null, float roughness = 0.55f, float metallic = 0f)
        {
            var part = new GameObject(mesh, position) { Name = name };
            if (scale != null) part.Scale = scale.Value;
            if (rotation != null) part.Rotation = rotation.Value;
            part.Material.Color = colour;
            part.Material.Roughness = roughness;
            part.Material.Metallic = metallic;
            Scene.Add(part);
            part.SetParent(root);
            return part;
        }

        Part("Fuselage", Primitives.Capsule(1.5f, 36f, 32), Vector3.Zero, white, rotation: quarter);
        Part("Bande", Primitives.Cylinder(1.52f, 1.6f, 32), new Vector3(0f, 0f, 4f), blue, rotation: quarter);
        Part("Cockpit", Primitives.Cube(1f), new Vector3(0f, 0.8f, 15.6f), dark, scale: new Vector3(1.9f, 0.45f, 1.3f), roughness: 0.3f, metallic: 0.2f);

        // Ailes en flèche : chaque moitié est tournée vers l'arrière
        var sweepL = Quaternion.FromAxisAngle(Vector3.UnitY, 0.38f) * Quaternion.FromAxisAngle(Vector3.UnitZ, 0.05f);
        var sweepR = Quaternion.FromAxisAngle(Vector3.UnitY, -0.38f) * Quaternion.FromAxisAngle(Vector3.UnitZ, -0.05f);
        Part("Aile gauche", Primitives.Cube(1f), new Vector3(-9.5f, -0.9f, -1.5f), grey, scale: new Vector3(18f, 0.35f, 4.6f), rotation: sweepL);
        Part("Aile droite", Primitives.Cube(1f), new Vector3(9.5f, -0.9f, -1.5f), grey, scale: new Vector3(18f, 0.35f, 4.6f), rotation: sweepR);

        // Réacteurs
        foreach (float side in new[] { -1f, 1f })
        {
            Part("Réacteur", Primitives.Cylinder(1.05f, 5f, 24), new Vector3(7f * side, -2.1f, 0.5f), grey, rotation: quarter, metallic: 0.3f);
            Part("Entrée d'air", Primitives.Cylinder(0.8f, 0.4f, 24), new Vector3(7f * side, -2.1f, 3.0f), dark, rotation: quarter);
        }

        // Empennage
        Part("Dérive", Primitives.Cube(1f), new Vector3(0f, 3.4f, -15.2f), red, scale: new Vector3(0.3f, 4.6f, 3.6f), rotation: Quaternion.FromAxisAngle(Vector3.UnitX, -0.42f));
        Part("Stabilisateur G", Primitives.Cube(1f), new Vector3(-4.3f, 0.6f, -15.8f), grey, scale: new Vector3(8.4f, 0.25f, 2.8f), rotation: sweepL);
        Part("Stabilisateur D", Primitives.Cube(1f), new Vector3(4.3f, 0.6f, -15.8f), grey, scale: new Vector3(8.4f, 0.25f, 2.8f), rotation: sweepR);
        return root;
    }

    // ---- Le vol -----------------------------------------------------------------------------------------------

    /// <summary>Où est l'avion à l'instant t : cap plein nord (-Z), monte à travers les nuages entre 2 s et 12,5 s.</summary>
    private static Color4 Lerp(Color4 a, Color4 b, float k) => new(a.R + (b.R - a.R) * k, a.G + (b.G - a.G) * k, a.B + (b.B - a.B) * k, 1f);

    private static Vector3 PlanePosition(float t)
    {
        float altitude = Path(t, (0f, new Vector3(0f, 1050f, 0f)), (2f, new Vector3(0f, 1100f, 0f)), (12.5f, new Vector3(0f, 2500f, 0f)),
                                 (18f, new Vector3(0f, 2650f, 0f))).Y;
        return new Vector3(18f * MathF.Sin(t * 0.3f), altitude, -330f * t);
    }

    public override void Animate(float t)
    {
        var position = PlanePosition(t);
        var ahead = PlanePosition(t + 0.2f);
        var forward = Vector3.Normalize(ahead - PlanePosition(t - 0.2f));

        // Virage doux : l'avion s'incline un peu
        float bank = 0.12f * MathF.Cos(t * 0.35f) - 0.05f * Smooth(t, 3f, 7f);
        var up = Vector3.Normalize(Vector3.UnitY * MathF.Cos(bank) + Vector3.Cross(forward, Vector3.UnitY) * MathF.Sin(bank) * -1f);
        var right = Vector3.Normalize(Vector3.Cross(up, forward));
        up = Vector3.Cross(forward, right);
        _plane.Position = position;
        _plane.Rotation = Quaternion.FromMatrix(new Matrix3(right, up, forward));

        // Caméra : quatre plans, relatifs à l'avion. Le soleil est à l'ouest (-X) : la caméra reste de ce côté pour éclairer l'avion,
        // puis passe devant lui pour finir face au soleil couchant.
        var cameraOffset = Path(t,
            (0f, new Vector3(-55f, -10f, 46f)),      // plan 1 : sous la couche, derrière et en dessous
            (4.5f, new Vector3(-48f, -2f, 38f)),
            (9f, new Vector3(-44f, 5f, 30f)),        // plan 2 : tout près, dans les nuages
            (12.5f, new Vector3(-50f, 8f, -40f)),    // plan 3 : devant, l'avion sort des nuages éclairé par le soleil
            (15f, new Vector3(18f, 14f, -70f)),
            (18f, new Vector3(52f, 9f, -10f)));      // plan 4 : à l'est, face au coucher de soleil
        var lookOffset = Path(t, (0f, new Vector3(-6f, 1f, -6f)), (9f, new Vector3(-3f, 0.5f, -2f)), (12.5f, Vector3.Zero), (18f, new Vector3(-30f, 6f, 0f)));
        Shoot(position + cameraOffset, position + lookOffset, fov: 52f - 10f * Smooth(t, 14f, 18f));

        // Les nuages : un banc se referme autour de l'avion pendant la traversée (4 à 9 s), puis une mer de nuages s'étend sous lui.
        // Ils se teintent d'orange à mesure que le soleil descend.
        if (_clouds != null)
        {
            _clouds.Coverage = 0.6f + 0.4f * Smooth(t, 3f, 5f) - 0.14f * Smooth(t, 9.5f, 12f);
            _clouds.Tint = Lerp(new Color4(1f, 1f, 1f, 1f), new Color4(1f, 0.66f, 0.42f, 1f), Smooth(t, 9f, 17f));
            _clouds.SunIntensity = 1.8f + 1.4f * Smooth(t, 9f, 17f);
        }

        // Dans le nuage : un voile blanc culmine au milieu de la traversée
        Game.Fog = 0.03f * Smooth(t, 5f, 6.6f) * (1f - Smooth(t, 7.4f, 9.2f));

        // Le soleil se couche tout au long du film
        if (_sun != null) _sun.TimeOfDay = 18.3f + 1.12f * Smooth(t, 0f, Duration);
    }
}

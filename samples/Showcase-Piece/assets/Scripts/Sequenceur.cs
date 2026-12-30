using SolciteEngine.Utils;

/// <summary>
/// Plans « lumière » de la vidéo showcase : une pièce avec une fenêtre, sans aucune lampe.
/// Le plan se choisit avec la variable d'environnement SHOT :
/// sans, saail, asail (images fixes), allume (la case SAAIL se coche), soleil, mur.
/// </summary>
public class Sequenceur : Sequencer
{
    private readonly string _shot = Environment.GetEnvironmentVariable("SHOT") ?? "allume";
    private GameObject _panel = null!;

    public Sequenceur()
    {
        Duration = 8f;
        Fps = 24;
        Samples = 4;
        Output = "piece.mp4";
    }

    public override void OnStart()
    {
        base.OnStart();
        foreach (var name in new[] { "Ground", "Ball", "Crate", "Ring" }) Game.Find(name)?.Destroy();
        Output = _shot + ".mp4";

        var white = new Color4(0.82f, 0.8f, 0.76f, 1f);
        var wood = new Color4(0.74f, 0.55f, 0.36f, 1f);
        var terracotta = new Color4(0.72f, 0.2f, 0.12f, 1f);
        var teal = new Color4(0.08f, 0.32f, 0.36f, 1f);
        var dark = new Color4(0.1f, 0.08f, 0.07f, 1f);
        var cream = new Color4(0.85f, 0.78f, 0.62f, 1f);

        // La pièce : x de -5 à 5, z de -4 à 4, 4 m de haut
        Box("Sol", -0.0f, -0.15f, 0, 10.6f, 0.3f, 8.6f, wood, 0.55f);
        Box("Plafond", 0, 4.15f, 0, 10.6f, 0.3f, 8.6f, white);
        Box("Mur fond", 0, 2, -4.15f, 10.6f, 4, 0.3f, terracotta);
        Box("Mur avant", 0, 2, 4.15f, 10.6f, 4, 0.3f, white);
        Box("Mur droit", 5.15f, 2, 0, 0.3f, 4, 8, white);

        // Mur gauche : une grande baie (z de -1.2 à 3.2) et un panneau qui peut s'écarter (z de -3.6 à -1.6)
        Box("Gauche coin", -5.15f, 2, -3.8f, 0.3f, 4, 0.4f, white);
        Box("Gauche entre", -5.15f, 2, -1.4f, 0.3f, 4, 0.4f, white);
        Box("Gauche bout", -5.15f, 2, 3.6f, 0.3f, 4, 0.8f, white);
        Box("Allege", -5.15f, 0.15f, 1f, 0.3f, 0.3f, 4.4f, white);
        Box("Linteau", -5.15f, 3.75f, 1f, 0.3f, 0.5f, 4.4f, white);
        foreach (float z in new[] { -0.1f, 1f, 2.1f })
            Box("Meneau", -5.15f, 1.9f, z, 0.12f, 3.2f, 0.07f, dark);
        _panel = Box("Panneau", -5.15f, 2, -2.6f, 0.3f, 4, 2.0f, white);

        // Mobilier
        Box("Tapis", -0.6f, 0.02f, -0.6f, 4.2f, 0.04f, 3.2f, cream);
        Box("Canape assise", -0.6f, 0.45f, -2.9f, 3.2f, 0.5f, 1.1f, teal);
        Box("Canape dossier", -0.6f, 1.05f, -3.5f, 3.2f, 0.9f, 0.35f, teal);
        Box("Accoudoir g", -2.35f, 0.65f, -3.0f, 0.3f, 0.8f, 1.2f, teal);
        Box("Accoudoir d", 1.15f, 0.65f, -3.0f, 0.3f, 0.8f, 1.2f, teal);
        Box("Table", -0.6f, 0.55f, -0.8f, 1.8f, 0.1f, 1f, wood, 0.3f);
        foreach (var (x, z) in new[] { (-1.4f, -1.2f), (0.2f, -1.2f), (-1.4f, -0.4f), (0.2f, -0.4f) })
            Box("Pied", x, 0.26f, z, 0.1f, 0.5f, 0.1f, dark);
        Box("Etagere", 4.7f, 1.2f, -2.4f, 0.6f, 2.4f, 2.2f, wood);
        for (int i = 0; i < 9; i++)
            Box("Livre", 4.35f, 2.65f, -3.3f + i * 0.2f, 0.3f, 0.5f - (i % 3) * 0.08f, 0.14f,
                i % 3 == 0 ? terracotta : i % 3 == 1 ? teal : cream);
        Put("Boule", Primitives.Sphere(0.5f, 48), 2.4f, 0.5f, -1.2f, new Color4(0.86f, 0.85f, 0.82f, 1f), 0.35f);
        Put("Pot", Primitives.Cylinder(0.3f, 0.6f, 32), -4.2f, 0.3f, -3.2f, terracotta, 0.6f);
        Put("Plante", Primitives.Sphere(0.55f, 32), -4.2f, 1.05f, -3.2f, new Color4(0.14f, 0.34f, 0.1f, 1f), 0.8f);

        var sun = Game.Sun!;
        sun.Direction = new Vector3(0.62f, -0.62f, -0.48f);
        sun.Intensity = 22f;
        Scene.Volume.Set("ToneMapping", "Exposure", 7f);

        var saail = Game.Saail;
        saail.Distance = 30f;
        saail.Quality = SaailQuality.High;
        saail.Intensity = 2.2f;
        saail.Mode = _shot == "asail" ? SaailMode.Advanced : SaailMode.Standard;
        saail.Enabled = _shot is not ("sans" or "allume");
    }

    private GameObject Box(string name, float x, float y, float z, float w, float h, float d, Color4 colour, float roughness = 0.9f)
    {
        var box = Put(name, Primitives.Cube(1f), x, y, z, colour, roughness);
        box.Scale = new Vector3(w, h, d);
        return box;
    }

    private GameObject Put(string name, Mesh mesh, float x, float y, float z, Color4 colour, float roughness)
    {
        var thing = new GameObject(mesh, new Vector3(x, y, z)) { Name = name };
        thing.Material.Color = colour;
        thing.Material.Roughness = roughness;
        thing.Material.Metallic = 0f;
        thing.Material.SpecularStrength = 0.15f;
        Scene.Add(thing);
        return thing;
    }

    public override void Animate(float t)
    {
        // Même cadre pour tous les plans : les comparaisons se coupent net
        Shoot(new Vector3(3.9f, 2.3f, 3.6f), new Vector3(-1.6f, 1.25f, -1.6f), fov: 68f);

        if (_shot == "allume" && t >= 3f) Game.Saail.Enabled = true;
        if (_shot == "soleil")
        {
            float k = Smooth(t, 0.5f, Duration - 0.5f);
            Game.Sun!.Direction = Vector3.Lerp(new Vector3(0.62f, -0.62f, -0.48f), new Vector3(0.78f, -0.36f, -0.5f), k);
        }
        if (_shot == "mur") _panel.Position = new Vector3(-5.45f, 2f, -2.6f + 0f) + new Vector3(0f, 4.1f * Smooth(t, 2f, 4.5f) - 0f, 0f) + new Vector3(0.3f * (1f - Smooth(t, 1f, 2f)), 0f, 0f);
    }
}

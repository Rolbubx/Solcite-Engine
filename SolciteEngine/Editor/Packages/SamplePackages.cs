using System.Text;
using SkiaSharp;

namespace SolciteEngine.Editor;

/// <summary>
/// Made-up packages that stand in for the real ones until packages are downloaded from GitHub: this is the only place the
/// editor gets a <see cref="PackageInfo"/> from. Two of them have a licence that is refused.
/// </summary>
public static class SamplePackages
{
    private static readonly Lazy<IReadOnlyList<PackageInfo>> Packages = new(Create);

    public static IReadOnlyList<PackageInfo> All => Packages.Value;

    public static PackageInfo? Find(string repo) => All.FirstOrDefault(p => p.Repo.Equals(repo, StringComparison.OrdinalIgnoreCase));

    private static IReadOnlyList<PackageInfo> Create()
    {
        const string author = "Solcite samples";
        byte[] tiles = Picture(256, Tiles), planks = Picture(256, Planks), rings = Picture(128, Rings);
        return new[]
        {
            new PackageInfo
            {
                Repo = "solcite-samples/orbit-around", Name = "Orbit Around", Author = author, Version = "1.2.0", License = "MIT",
                Description = "A script that makes an object circle around the point where it starts.",
                Preview = Picture(128, Orbit),
                Files = new[] { Text("Scripts/OrbitAround.cs", OrbitScript), Text("LICENSE", Mit), Text("README.md", "# Orbit Around\n\nAttach `OrbitAround` to an object and press Play.\n") },
            },
            new PackageInfo
            {
                Repo = "solcite-samples/pulse-rings", Name = "Pulse Rings", Author = author, Version = "0.4.1", License = "Zlib", ArtLicense = "CC0-1.0",
                Description = "A glowing surface shader with rings that travel along the object, and a ring texture.",
                Preview = rings,
                Files = new[] { Text("Shaders/PulseRings.shader", RingsShader), new PackageFile("Textures/rings.png", rings), Text("LICENSE", Zlib) },
            },
            new PackageInfo
            {
                Repo = "solcite-samples/bathroom-tiles", Name = "Bathroom Tiles", Author = author, Version = "2.0", License = "CC0-1.0",
                Description = "A tileable wall texture, 256 x 256.",
                Preview = tiles, Files = new[] { new PackageFile("Textures/bathroom-tiles.png", tiles) },
            },
            new PackageInfo
            {
                Repo = "solcite-samples/wood-planks", Name = "Wood Planks", Author = author, Version = "1.0", License = "CC-BY-4.0",
                Description = "A tileable floor texture, 256 x 256. Its author has to be credited: the CREDITS file of your game does it.",
                Preview = planks, Files = new[] { new PackageFile("Textures/wood-planks.png", planks) },
            },
            new PackageInfo
            {
                Repo = "solcite-samples/spline-tools", Name = "Spline Tools", Author = author, Version = "3.1.0", License = "GPL-3.0-only",
                Description = "Shows a refused package: the GPL would apply to the whole game.",
                Preview = Picture(128, Spline), Files = new[] { Text("Scripts/SplineTools.cs", "public class SplineTools : Script { }\n") },
            },
            new PackageInfo
            {
                Repo = "solcite-samples/cartoon-badges", Name = "Cartoon Badges", Author = author, Version = "1.1", License = "CC-BY-NC-4.0",
                Description = "Shows a refused package: this licence forbids selling the game.",
                Files = new[] { new PackageFile("Textures/badges.png", rings) },
            },
        };
    }

    private static PackageFile Text(string path, string text) => new(path, Encoding.UTF8.GetBytes(text.ReplaceLineEndings("\n")));

    // ---- pictures --------------------------------------------------------------------------------

    private static byte[] Picture(int size, Action<SKCanvas, SKPaint, float> draw)
    {
        using var bitmap = new SKBitmap(size, size);
        using var canvas = new SKCanvas(bitmap);
        using var paint = new SKPaint { IsAntialias = true };
        draw(canvas, paint, size);
        using var data = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }

    private static void Orbit(SKCanvas canvas, SKPaint paint, float s)
    {
        canvas.Clear(new SKColor(28, 34, 52));
        (paint.Style, paint.StrokeWidth, paint.Color) = (SKPaintStyle.Stroke, s * 0.025f, new SKColor(120, 140, 190));
        canvas.DrawOval(s * 0.5f, s * 0.5f, s * 0.38f, s * 0.2f, paint);
        (paint.Style, paint.Color) = (SKPaintStyle.Fill, new SKColor(236, 188, 58));
        canvas.DrawCircle(s * 0.5f, s * 0.5f, s * 0.13f, paint);
        paint.Color = new SKColor(110, 190, 240);
        canvas.DrawCircle(s * 0.8f, s * 0.62f, s * 0.06f, paint);
    }

    private static void Rings(SKCanvas canvas, SKPaint paint, float s)
    {
        canvas.Clear(new SKColor(30, 14, 44));
        (paint.Style, paint.StrokeWidth) = (SKPaintStyle.Stroke, s * 0.045f);
        for (int i = 1; i <= 4; i++)
        {
            paint.Color = new SKColor(235, 90, 180, (byte)(270 - i * 50));
            canvas.DrawCircle(s * 0.5f, s * 0.5f, s * 0.11f * i, paint);
        }
    }

    private static void Tiles(SKCanvas canvas, SKPaint paint, float s)
    {
        canvas.Clear(new SKColor(214, 218, 220));
        for (int i = 0; i < 16; i++)
        {
            paint.Color = (i * 7 % 5) switch { 0 => new SKColor(64, 140, 160), 1 => new SKColor(74, 156, 176), _ => new SKColor(84, 170, 188) };
            canvas.DrawRoundRect(i % 4 * s / 4f + s * 0.01f, i / 4 * s / 4f + s * 0.01f, s * 0.23f, s * 0.23f, s * 0.015f, s * 0.015f, paint);
        }
    }

    private static void Planks(SKCanvas canvas, SKPaint paint, float s)
    {
        canvas.Clear(new SKColor(58, 36, 20));
        for (int i = 0; i < 5; i++)
        {
            paint.Color = new SKColor((byte)(140 + i * 13 % 30), (byte)(92 + i * 17 % 24), 54);
            canvas.DrawRect(0f, i * s / 5f + s * 0.006f, s, s / 5f - s * 0.012f, paint);
            paint.Color = new SKColor(58, 36, 20);
            canvas.DrawRect((i * 0.37f + 0.2f) % 1f * s, i * s / 5f, s * 0.01f, s / 5f, paint);
        }
    }

    private static void Spline(SKCanvas canvas, SKPaint paint, float s)
    {
        canvas.Clear(new SKColor(24, 44, 36));
        using var path = new SKPath();
        path.MoveTo(s * 0.14f, s * 0.75f);
        path.CubicTo(s * 0.35f, s * 0.05f, s * 0.6f, s * 0.95f, s * 0.86f, s * 0.25f);
        (paint.Style, paint.StrokeWidth, paint.Color) = (SKPaintStyle.Stroke, s * 0.05f, new SKColor(110, 214, 150));
        canvas.DrawPath(path, paint);
    }

    // ---- texts -----------------------------------------------------------------------------------

    private const string OrbitScript = """
        /// <summary>Circles around the point where the object starts.</summary>
        public class OrbitAround : Script
        {
            public float Radius = 2f;
            public float DegreesPerSecond = 60f;

            private Vector3 _centre;
            private float _angle;

            public override void OnStart() => _centre = Self.Position;

            public override void OnUpdate(float deltaTime)
            {
                _angle += MathHelper.DegreesToRadians(DegreesPerSecond) * deltaTime;
                Self.Position = _centre + new Vector3(MathF.Cos(_angle), 0f, MathF.Sin(_angle)) * Radius;
            }
        }

        """;

    private const string RingsShader = """
        // PulseRings: glowing rings that travel up the object.
        param color Tint = (0.92, 0.35, 0.7)
        param float Speed = 1.5 range 0 10
        param float Rings = 4.0 range 1 20

        surface
        {
            float ring = 0.5 + 0.5 * sin(position.y * Rings - time * Speed);
            albedo = base * 0.4;
            emission = Tint * pow(ring, 6.0);
        }

        """;

    private const string Mit = """
        MIT License

        Copyright (c) 2026 Solcite samples

        Permission is hereby granted, free of charge, to any person obtaining a copy
        of this software and associated documentation files (the "Software"), to deal
        in the Software without restriction, including without limitation the rights
        to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
        copies of the Software, and to permit persons to whom the Software is
        furnished to do so, subject to the following conditions:

        The above copyright notice and this permission notice shall be included in all
        copies or substantial portions of the Software.

        THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
        IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
        FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
        AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
        LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
        OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
        SOFTWARE.

        """;

    private const string Zlib = """
        Copyright (c) 2026 Solcite samples

        This software is provided 'as-is', without any express or implied warranty. In
        no event will the authors be held liable for any damages arising from the use
        of this software.

        Permission is granted to anyone to use this software for any purpose, including
        commercial applications, and to alter it and redistribute it freely, subject to
        the following restrictions:

        1. The origin of this software must not be misrepresented; you must not claim
           that you wrote the original software. If you use this software in a product,
           an acknowledgment in the product documentation would be appreciated but is
           not required.
        2. Altered source versions must be plainly marked as such, and must not be
           misrepresented as being the original software.
        3. This notice may not be removed or altered from any source distribution.

        """;
}

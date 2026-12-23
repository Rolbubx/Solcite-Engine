using System.Text;
using SolciteEngine.Core;
using SolciteEngine.Editor;
using SolciteEngine.Editor.Export;
using Xunit;

namespace SolciteEngine.Tests;

/// <summary>Touches the global ModelCache.Pack, so these tests live in one class and never run in parallel with each other.</summary>
public sealed class AssetPackTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "solcite-pack-" + Guid.NewGuid().ToString("N"));
    private string Assets => Path.Combine(_root, "Assets");
    private string PackFile => Path.Combine(_root, "Assets.pak");
    private string Cache => Path.Combine(_root, "cache");

    public AssetPackTests() => Directory.CreateDirectory(Assets);

    public void Dispose()
    {
        ModelCache.Pack?.Dispose();
        ModelCache.Pack = null;
        Directory.Delete(_root, recursive: true);
    }

    private void Put(string relative, byte[] data)
    {
        string file = Path.Combine(Assets, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllBytes(file, data);
    }

    private static byte[] Text(int repeat) => Encoding.UTF8.GetBytes(string.Concat(Enumerable.Repeat("v 1.0 2.0 3.0\nvn 0 1 0\n", repeat)));

    private static byte[] Noise(int length)
    {
        var data = new byte[length];
        new Random(7).NextBytes(data);
        return data;
    }

    [Fact]
    public void FilesComeBackIdenticalAndCompressibleOnesShrink()
    {
        var obj = Text(5000);
        var png = Noise(4000);   // stands in for a png: already compressed
        Put("Models/box/box.obj", obj);
        Put("Textures/crate.png", png);

        var result = AssetPackWriter.Write(Assets, PackFile, 5, 22);
        Assert.Equal(2, result.Files);
        Assert.True(result.PackBytes < result.RawBytes / 2, $"{result.PackBytes} of {result.RawBytes}");

        using var pack = AssetPack.Open(PackFile, Cache, "game")!;
        Assert.Equal(2, pack.Count);
        Assert.Equal(AssetPack.CodecBrotli, pack.Entries.Single(e => e.Path.EndsWith("box.obj")).Codec);
        Assert.Equal(AssetPack.CodecRaw, pack.Entries.Single(e => e.Path.EndsWith("crate.png")).Codec);

        Assert.Equal(obj, File.ReadAllBytes(pack.Extract("Assets/Game/Models/box/box.obj")!));
        Assert.Equal(png, File.ReadAllBytes(pack.Extract(@"Assets\Game\Textures\CRATE.png")!));   // '\' and case do not matter
        Assert.Null(pack.Extract("Assets/Game/Textures/missing.png"));
    }

    [Fact]
    public void AModelIsUnpackedWithTheFilesBesideIt()
    {
        Put("Models/tree/tree.obj", Text(50));
        Put("Models/tree/tree.mtl", Text(5));
        Put("Models/tree/bark.png", Noise(300));
        Put("Models/rock/rock.obj", Text(50));

        AssetPackWriter.Write(Assets, PackFile, 5, 22);
        using var pack = AssetPack.Open(PackFile, Cache, "game")!;
        string obj = pack.Extract("Assets/Game/Models/tree/tree.obj")!;

        Assert.True(File.Exists(Path.Combine(Path.GetDirectoryName(obj)!, "tree.mtl")));
        Assert.True(File.Exists(Path.Combine(Path.GetDirectoryName(obj)!, "bark.png")));
        Assert.False(File.Exists(Path.Combine(pack.CacheFolder, "Assets", "Game", "Models", "rock", "rock.obj")));   // other models wait
    }

    [Fact]
    public void ResolvePathUnpacksFromTheMountedPack()
    {
        var data = Text(200);
        Put("Sounds/hit.wav", data);
        AssetPackWriter.Write(Assets, PackFile, 5, 22);
        ModelCache.Pack = AssetPack.Open(PackFile, Cache, "game");

        string path = ModelCache.ResolvePath("Assets/Game/Sounds/hit.wav");
        Assert.StartsWith(ModelCache.Pack!.CacheFolder, path);
        Assert.Equal(data, File.ReadAllBytes(path));
    }

    [Fact]
    public void PrefetchUnpacksEverythingInTheBackground()
    {
        for (int i = 0; i < 20; i++) Put($"Textures/t{i}.txt", Text(100 + i));
        AssetPackWriter.Write(Assets, PackFile, 5, 22);
        using var pack = AssetPack.Open(PackFile, Cache, "game")!;
        pack.StartPrefetch(2);
        for (int wait = 0; wait < 200 && pack.IsPrefetching; wait++) Thread.Sleep(25);

        Assert.Equal(20, pack.PrefetchedCount);
        for (int i = 0; i < 20; i++) Assert.True(File.Exists(Path.Combine(pack.CacheFolder, "Assets", "Game", "Textures", $"t{i}.txt")));
    }

    [Fact]
    public void ADamagedEntryIsRefusedNotUnpackedWrong()
    {
        Put("Textures/a.txt", Text(300));
        AssetPackWriter.Write(Assets, PackFile, 5, 22);

        byte[] bytes = File.ReadAllBytes(PackFile);
        bytes[AssetPack.HeaderSize + 5] ^= 0xFF;   // inside the first entry's data
        File.WriteAllBytes(PackFile, bytes);

        using var pack = AssetPack.Open(PackFile, Cache, "game")!;
        Assert.Null(pack.Extract("Assets/Game/Textures/a.txt"));
    }

    [Fact]
    public void ANonPackFileIsNotOpened()
    {
        File.WriteAllText(PackFile, "this is not a pack at all, just some text");
        Assert.Null(AssetPack.Open(PackFile, Cache, "game"));
    }

    [Fact]
    public void CompilingAgainWithoutChangesReusesThePack()
    {
        Put("Models/a/a.obj", Text(400));
        var first = AssetPackWriter.Write(Assets, PackFile, 5, 22);
        Assert.False(first.Reused);

        string next = Path.Combine(_root, "next.pak");
        var again = AssetPackWriter.Write(Assets, next, 5, 22, previousPack: PackFile);
        Assert.True(again.Reused);
        Assert.Equal(File.ReadAllBytes(PackFile), File.ReadAllBytes(next));

        Put("Models/a/a.obj", Text(401));   // an asset changed
        Assert.False(AssetPackWriter.Write(Assets, next, 5, 22, previousPack: PackFile).Reused);
        Assert.False(AssetPackWriter.Write(Assets, next, 9, 24, previousPack: PackFile).Reused);   // other settings: not the same pack
    }

    [Fact]
    public void ANewPackRemovesTheCacheOfTheOldOne()
    {
        Put("Textures/a.txt", Text(100));
        AssetPackWriter.Write(Assets, PackFile, 5, 22);
        string oldCache;
        using (var old = AssetPack.Open(PackFile, Cache, "game")!) { old.Extract("Assets/Game/Textures/a.txt"); oldCache = old.CacheFolder; }
        Assert.True(Directory.Exists(oldCache));

        Put("Textures/b.txt", Text(100));
        AssetPackWriter.Write(Assets, PackFile, 5, 22);
        using var current = AssetPack.Open(PackFile, Cache, "game")!;
        Assert.NotEqual(oldCache, current.CacheFolder);
        Assert.False(Directory.Exists(oldCache));
    }

    [Fact]
    public void TheCrcMatchesTheZipOne() => Assert.Equal(0xCBF43926u, Crc32.Compute(Encoding.ASCII.GetBytes("123456789")));

    [Fact]
    public void PackingDefaultsToLooseFiles() => Assert.Equal(AssetPacking.Loose, new BuildSettings().Packing);
}

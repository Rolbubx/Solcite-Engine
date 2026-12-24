using SolciteEngine.Core;
using OpenTK.Mathematics;
using Xunit;

namespace SolciteEngine.Tests;

public sealed class RainMapTests
{
    [Fact]
    public void TheMiddleStaysUntilTheCameraIsWellOffIt()
    {
        var middle = RainMap.Recentre(null, new Vector3(1f, 2f, 3f));
        Assert.Equal(new Vector3(1f, 2f, 3f), middle);
        Assert.Equal(middle, RainMap.Recentre(middle, middle + new Vector3(7f, 20f, -7f)));
        var far = middle + new Vector3(9f, 0f, 0f);
        Assert.Equal(far, RainMap.Recentre(middle, far));
    }

    [Fact]
    public void AChangeFadesInOverTime()
    {
        Assert.Equal(0f, RainMap.Progress(10f, 10f));
        Assert.Equal(0.5f, RainMap.Progress(10f, 10f + RainMap.FadeTime * 0.5f), 4);
        Assert.Equal(1f, RainMap.Progress(10f, 100f));
        Assert.Equal(1f, RainMap.Progress(float.NegativeInfinity, 0f));
        Assert.Equal(1f, RainMap.Progress(10f, 1f));   // a clock that started again must not freeze it
    }

    [Fact]
    public void WhatIsHigherIsNearerInTheMap()
    {
        var middle = new Vector3(10f, 0f, -5f);
        var view = RainMap.View(middle);
        var roof = Vector3.TransformPosition(middle + new Vector3(3f, 3f, 3f), view);
        var floor = Vector3.TransformPosition(middle + new Vector3(3f, 0f, 3f), view);
        Assert.Equal(roof.X, floor.X, 4);
        Assert.Equal(roof.Y, floor.Y, 4);
        Assert.True(roof.Z < floor.Z);
        Assert.InRange(floor.X, -1f, 1f);
        var outside = Vector3.TransformPosition(middle + new Vector3(RainMap.Width, 0f, 0f), view);
        Assert.True(MathF.Abs(outside.X) > 1f);
    }
}

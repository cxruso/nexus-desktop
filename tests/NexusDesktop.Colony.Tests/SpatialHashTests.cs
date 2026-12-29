using NexusDesktop.Colony.Agents;
using NexusDesktop.Colony.World;

namespace NexusDesktop.Colony.Tests;

public class SpatialHashTests
{
    [Fact]
    public void Finds_exactly_the_ants_a_full_search_finds()
    {
        var boxes = new[] { new Enclosure(1, 70, 41, Climate.Default), new Enclosure(4, 30, 90, Climate.Default) };
        var rng = Rng.For(11, 0);
        var hash = new SpatialHash();
        Span<int> found = new int[500];
        foreach (int count in new[] { 0, 1, 300, 40 })                    // also shrinking again
        {
            var ants = new Ant[count];
            for (int i = 0; i < count; i++)
            {
                var e = boxes[rng.NextUInt() % 2];
                ants[i] = new Ant { Id = i + 1, Enclosure = e.Id, X = rng.Range(1, e.Width - 1), Y = rng.Range(1, e.Height - 1) };
            }
            hash.Rebuild(boxes, ants);
            for (int q = 0; q < 200; q++)
            {
                int box = q % 2 == 0 ? 1 : 4;
                float x = rng.Range(-10, 80), y = rng.Range(-10, 100), r = rng.Range(0, 25);
                int n = hash.Near(box, x, y, r, found);
                var expected = Enumerable.Range(0, count).Where(i => ants[i].Enclosure == box
                    && (ants[i].X - x) * (ants[i].X - x) + (ants[i].Y - y) * (ants[i].Y - y) <= r * r);
                Assert.Equal(expected, found[..n].ToArray().Order());
            }
        }
    }

    [Fact]
    public void A_full_answer_stops_and_an_unknown_enclosure_is_empty()
    {
        var box = new Enclosure(1, 32, 32, Climate.Default);
        var ants = Enumerable.Range(1, 20).Select(i => new Ant { Id = i, Enclosure = 1, X = 16, Y = 16 }).ToArray();
        var hash = new SpatialHash();
        hash.Rebuild(new[] { box }, ants);
        var found = new int[8];
        Assert.Equal(8, hash.Near(1, 16, 16, 1, found));
        Assert.Equal(Enumerable.Range(0, 8), found);                      // in ant order
        Assert.Equal(0, hash.Near(2, 16, 16, 1, found));
        Assert.Equal(0, hash.Near(1, 16, 16, float.NaN, found));
    }
}

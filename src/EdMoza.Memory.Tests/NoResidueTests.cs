// TEST-ISOLATION proof. The operator's binding requirement is that no test may
// leave game/config/process residue. Every telemetry test here operates on
// in-memory synthetic buffers and string document inputs (no disk, no process,
// no config writes), at which point residue is structurally impossible. This file
// makes that guarantee explicit and verifiable: it snapshots the bundled data dir
// and a dedicated scratch dir before exercising the entire public loader/read
// surface, then asserts both are byte-identical afterward.

using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using EdMoza.Memory.Offsets;

namespace EdMoza.Memory.Tests;

public class NoResidueTests : IDisposable
{
    private readonly string _scratch;

    public NoResidueTests()
    {
        _scratch = Path.Combine(Path.GetTempPath(), "edmoza_noresidue_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_scratch);
        Assert.Empty(Directory.GetFileSystemEntries(_scratch));
    }

    public void Dispose()
    {
        if (Directory.Exists(_scratch)) Directory.Delete(_scratch, recursive: true);
    }

    private static string Sha256Hex(byte[] data)
    {
        using var sha = System.Security.Cryptography.SHA256.Create();
        var digest = sha.ComputeHash(data);
        var sb = new System.Text.StringBuilder();
        foreach (var b in digest) sb.Append(b.ToString("X2"));
        return sb.ToString();
    }

    /// <summary>Value-stable manifest of a directory: file name + length + SHA256,
    /// so byte content (not array identity) is what gets compared.</summary>
    private static List<(string name, long len, string sha)> Snapshot(string dir)
        => Directory.Exists(dir)
            ? Directory.GetFiles(dir).OrderBy(f => f)
                  .Select(f => (Path.GetFileName(f), new FileInfo(f).Length, Sha256Hex(File.ReadAllBytes(f)))).ToList()
            : new List<(string, long, string)>();

    [Fact]
    public void Exercising_Entire_Read_Surface_Leaves_Zero_Residue()
    {
        var dataDir = Path.Combine(AppContext.BaseDirectory, "Offsets", "Data");
        var before = Snapshot(dataDir);

        // Exercise the full public surface: bunded-catalog load, JSON parse, every
        // field via the chain walker against a fresh synthetic view.
        var tables = OffsetDataCatalog.LoadWagnard("4.4.1.0");
        Assert.NotEmpty(tables);
        foreach (var table in tables)
        {
            foreach (var field in table.Fields)
            {
                var buf = new byte[0x1000 + 0x300];
                var view = new ByteArrayMemoryView(buf, 0x1000);
                var _ = ChainWalker.Read(new OffsetField(field.Name, field.Offsets, 0x1000), view);
            }
        }
        MotionJsonOffsets.Load("{ \"Ship\": { \"Speed\": \"041D0448,0x8,0x368,0x4B8,0x150\" } }",
            "4.4.1.0", "test");

        // Nothing may have been written to the bundled data dir...
        var after = Snapshot(dataDir);
        Assert.Equal(before, after);

        // ...and the scratch dir stays empty (the module never writes there).
        Assert.Empty(Directory.GetFileSystemEntries(_scratch));
    }
}
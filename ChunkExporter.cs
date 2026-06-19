using System;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;
using WorldExporter.Exporters;

namespace WorldExporter;

public class ChunkExporter
{
    private readonly ICoreClientAPI capi;
    private readonly IClientWorldAccessor world;

    public ChunkExporter(ICoreClientAPI api, IClientWorldAccessor worldAccessor)
    {
        capi = api;
        world = worldAccessor;
    }

    public void ExportRegionToChunks(
        BlockPos regionStart,
        BlockPos regionEnd,
        string format,
        string outputPath,
        RenderPassConfig passConfig = null)
    {
        passConfig ??= RenderPassConfig.All();

        WorldExporterModSystem.WorldExporterChat($"Exporting to {format.ToUpper()}...");

        var collector = new ChunkMeshCollector(capi, world);
        var stream = collector.StreamChunksInRegion(regionStart, regionEnd, passConfig);

        switch (format.ToLower())
        {
            case "stl":
                STLExporter.Export(stream, regionStart, outputPath, capi);
                break;
            case "obj":
                OBJExporter.Export(stream, regionStart, outputPath, capi);
                break;
            default:
                throw new ArgumentException($"Unknown format: {format}");
        }
    }
}

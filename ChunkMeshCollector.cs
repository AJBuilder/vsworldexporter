using System;
using System.Collections.Generic;
using System.Reflection;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;
using Vintagestory.Client.NoObf;

namespace WorldExporter;

public struct MeshDataWithPosition
{
    public MeshData Mesh;
    public Vec3i WorldPosition;
    public int AtlasNumber;
    public EnumChunkRenderPass Pass;
}

public class ChunkMeshCollector
{
    private readonly ICoreClientAPI capi;
    private readonly IClientWorldAccessor world;

    public ChunkMeshCollector(ICoreClientAPI api, IClientWorldAccessor worldAccessor)
    {
        capi = api;
        world = worldAccessor;
    }

    public IEnumerable<MeshDataWithPosition> StreamChunksInRegion(
        BlockPos regionStart,
        BlockPos regionEnd,
        RenderPassConfig passConfig)
    {
        Vec3i chunkStart = new Vec3i(regionStart.X / 32, regionStart.Y / 32, regionStart.Z / 32);
        Vec3i chunkEnd = new Vec3i((regionEnd.X + 31) / 32, (regionEnd.Y + 31) / 32, (regionEnd.Z + 31) / 32);

        WorldExporterModSystem.WorldExporterLog($"Chunk range: ({chunkStart.X}, {chunkStart.Y}, {chunkStart.Z}) to ({chunkEnd.X}, {chunkEnd.Y}, {chunkEnd.Z})");

        ChunkTesselator tesselator;
        try
        {
            var clientMain = capi.World as ClientMain;
            tesselator = clientMain?.TerrainChunkTesselator;
            if (tesselator == null)
            {
                WorldExporterModSystem.WorldExporterLog("Cannot access ChunkTesselator via ClientMain");
                yield break;
            }
        }
        catch (Exception e)
        {
            WorldExporterModSystem.WorldExporterLog($"Error accessing ChunkTesselator: {e.Message}");
            yield break;
        }

        var tessChunkType = typeof(TesselatedChunk);
        var f_chunk = tessChunkType.GetField("chunk", BindingFlags.Instance | BindingFlags.NonPublic);
        var f_cullVisible = tessChunkType.GetField("CullVisible", BindingFlags.Instance | BindingFlags.NonPublic);
        var f_positionX = tessChunkType.GetField("positionX", BindingFlags.Instance | BindingFlags.NonPublic);
        var f_positionYAndDimension = tessChunkType.GetField("positionYAndDimension", BindingFlags.Instance | BindingFlags.NonPublic);
        var f_positionZ = tessChunkType.GetField("positionZ", BindingFlags.Instance | BindingFlags.NonPublic);
        var f_centerParts = tessChunkType.GetField("centerParts", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
        var f_edgeParts = tessChunkType.GetField("edgeParts", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);

        var tesselatorType = tesselator.GetType();
        var f_started = tesselatorType.GetField("started", BindingFlags.Instance | BindingFlags.NonPublic);
        var f_blocksFast = tesselatorType.GetField("blocksFast", BindingFlags.Instance | BindingFlags.NonPublic);
        var f_lightConverter = tesselatorType.GetField("lightConverter", BindingFlags.Instance | BindingFlags.NonPublic);
        var f_vars = tesselatorType.GetField("vars", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);

        var partType = typeof(TesselatedChunkPart);
        var p_pass = partType.GetField("pass", BindingFlags.Instance | BindingFlags.NonPublic);
        var p_meshLod0 = partType.GetField("modelDataLod0", BindingFlags.Instance | BindingFlags.NonPublic);
        var p_meshLod1 = partType.GetField("modelDataLod1", BindingFlags.Instance | BindingFlags.NonPublic);
        var p_meshLod2Near = partType.GetField("modelDataNotLod2Far", BindingFlags.Instance | BindingFlags.NonPublic);
        var p_atlas = partType.GetField("atlasNumber", BindingFlags.Instance | BindingFlags.NonPublic);

        int totalChunks = (chunkEnd.X - chunkStart.X + 1) * (chunkEnd.Y - chunkStart.Y + 1) * (chunkEnd.Z - chunkStart.Z + 1);
        int completedChunks = 0;

        for (int cy = chunkStart.Y; cy <= chunkEnd.Y; cy++)
        {
            for (int cz = chunkStart.Z; cz <= chunkEnd.Z; cz++)
            {
                for (int cx = chunkStart.X; cx <= chunkEnd.X; cx++)
                {
                    var chunk = world.BlockAccessor.GetChunk(cx, cy, cz);
                    if (chunk == null || chunk.Empty)
                    {
                        completedChunks++;
                        continue;
                    }

                    var clientChunk = (ClientChunk)chunk;
                    bool unpacked = false;
                    try
                    {
                        clientChunk.Unpack_ReadOnly();
                        unpacked = true;
                    }
                    catch (Exception e)
                    {
                        WorldExporterModSystem.WorldExporterLog($"Failed to unpack chunk ({cx}, {cy}, {cz}): {e.Message}");
                    }
                    if (!unpacked) { completedChunks++; continue; }

                    bool neighborsOk = true;
                    for (int dy = -1; dy <= 1 && neighborsOk; dy++)
                        for (int dz = -1; dz <= 1 && neighborsOk; dz++)
                            for (int dx = -1; dx <= 1 && neighborsOk; dx++)
                            {
                                if (cy == 0 && dy == -1) continue;
                                if (world.BlockAccessor.GetChunk(cx + dx, cy + dy, cz + dz) == null)
                                {
                                    WorldExporterModSystem.WorldExporterLog($"Chunk ({cx}, {cy}, {cz}) neighbor ({cx + dx}, {cy + dy}, {cz + dz}) not loaded - skipping");
                                    neighborsOk = false;
                                }
                            }
                    if (!neighborsOk) { completedChunks++; continue; }

                    object tessChunk;
                    try
                    {
                        tessChunk = Activator.CreateInstance(tessChunkType);
                        f_chunk.SetValue(tessChunk, clientChunk);
                        f_cullVisible.SetValue(tessChunk, clientChunk.CullVisible);
                        f_positionX.SetValue(tessChunk, cx * 32);
                        f_positionYAndDimension.SetValue(tessChunk, cy * 32);
                        f_positionZ.SetValue(tessChunk, cz * 32);
                    }
                    catch (Exception e)
                    {
                        WorldExporterModSystem.WorldExporterLog($"Failed to prepare TesselatedChunk for ({cx}, {cy}, {cz}): {e.Message}");
                        completedChunks++;
                        continue;
                    }

                    Vec3i worldPos = new Vec3i(cx * 32, cy * 32, cz * 32);

                    lock (tesselator.ReloadLock)
                    {
                        bool tesselatorReady = true;
                        bool nowProcessed = false;
                        Array centerParts = null;
                        Array edgeParts = null;

                        try
                        {
                            if (!(bool)(f_started?.GetValue(tesselator) ?? false))
                            {
                                WorldExporterModSystem.WorldExporterLog($"ChunkTesselator not started - skipping chunk ({cx}, {cy}, {cz})");
                                tesselatorReady = false;
                            }
                            else if (f_blocksFast?.GetValue(tesselator) == null)
                            {
                                WorldExporterModSystem.WorldExporterLog($"ChunkTesselator.blocksFast is null - skipping chunk ({cx}, {cy}, {cz})");
                                tesselatorReady = false;
                            }
                            else if (f_lightConverter?.GetValue(tesselator) == null)
                            {
                                WorldExporterModSystem.WorldExporterLog($"ChunkTesselator.lightConverter is null - skipping chunk ({cx}, {cy}, {cz})");
                                tesselatorReady = false;
                            }

                            if (tesselatorReady)
                            {
                                var vars = f_vars?.GetValue(tesselator);
                                if (vars != null)
                                {
                                    var varsType = vars.GetType();
                                    var blockEntitiesField = varsType.GetField("blockEntitiesOfChunk", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
                                    blockEntitiesField?.SetValue(vars, clientChunk.BlockEntities);

                                    var rainHeightMapField = varsType.GetField("rainHeightMap", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
                                    if (rainHeightMapField != null)
                                    {
                                        var mapChunk = clientChunk.MapChunk;
                                        var rainHeightMap = mapChunk?.RainHeightMap ?? CreateDummyHeightMap();
                                        rainHeightMapField.SetValue(vars, rainHeightMap);
                                    }
                                }

                                tesselator.NowProcessChunk(cx, cy, cz, (TesselatedChunk)tessChunk, skipChunkCenter: false);
                                nowProcessed = true;

                                centerParts = f_centerParts?.GetValue(tessChunk) as Array;
                                edgeParts = f_edgeParts?.GetValue(tessChunk) as Array;
                            }
                        }
                        catch (Exception e)
                        {
                            WorldExporterModSystem.WorldExporterLog($"Error processing chunk ({cx}, {cy}, {cz}): {e.Message}");
                        }

                        if (nowProcessed)
                        {
                            foreach (var part in IterateParts(centerParts, edgeParts))
                            {
                                if (part == null) continue;

                                EnumChunkRenderPass pass;
                                MeshData meshLod0, meshLod1, meshLod2Near;
                                int atlasNumber;
                                try
                                {
                                    pass = (EnumChunkRenderPass)p_pass.GetValue(part);
                                    if (!passConfig.ShouldExport(pass)) continue;

                                    meshLod0 = p_meshLod0.GetValue(part) as MeshData;
                                    meshLod1 = p_meshLod1.GetValue(part) as MeshData;
                                    meshLod2Near = p_meshLod2Near.GetValue(part) as MeshData;
                                    atlasNumber = (int)p_atlas.GetValue(part);
                                }
                                catch (Exception e)
                                {
                                    WorldExporterModSystem.WorldExporterLog($"Failed reading part for chunk ({cx}, {cy}, {cz}): {e.Message}");
                                    continue;
                                }

                                if (meshLod0 != null && meshLod0.VerticesCount > 0)
                                    yield return new MeshDataWithPosition { Mesh = meshLod0, WorldPosition = worldPos, AtlasNumber = atlasNumber, Pass = pass };
                                if (meshLod1 != null && meshLod1.VerticesCount > 0)
                                    yield return new MeshDataWithPosition { Mesh = meshLod1, WorldPosition = worldPos, AtlasNumber = atlasNumber, Pass = pass };
                                if (meshLod2Near != null && meshLod2Near.VerticesCount > 0)
                                    yield return new MeshDataWithPosition { Mesh = meshLod2Near, WorldPosition = worldPos, AtlasNumber = atlasNumber, Pass = pass };
                            }
                        }
                    }

                    completedChunks++;
                    if (completedChunks % 10 == 0 || completedChunks == totalChunks)
                        WorldExporterModSystem.WorldExporterChat($"Processing chunks: {completedChunks}/{totalChunks}");
                }
            }
        }
    }

    private static IEnumerable<object> IterateParts(Array centerParts, Array edgeParts)
    {
        if (centerParts != null)
            foreach (var p in centerParts) yield return p;
        if (edgeParts != null)
            foreach (var p in edgeParts) yield return p;
    }

    public BlockPos RoundToChunkBoundary(BlockPos pos)
    {
        int cx = (pos.X / 32) * 32;
        int cy = (pos.Y / 32) * 32;
        int cz = (pos.Z / 32) * 32;
        return new BlockPos(cx, cy, cz, pos.dimension);
    }

    public BlockPos RoundUpToChunkBoundary(BlockPos pos)
    {
        int cx = ((pos.X + 31) / 32) * 32;
        int cy = ((pos.Y + 31) / 32) * 32;
        int cz = ((pos.Z + 31) / 32) * 32;
        return new BlockPos(cx, cy, cz, pos.dimension);
    }

    private ushort[] CreateDummyHeightMap()
    {
        int mapChunkSize = world.BlockAccessor.MapSizeX / world.BlockAccessor.RegionSize;
        ushort[] heightMap = new ushort[mapChunkSize * mapChunkSize];
        ushort maxHeight = (ushort)(world.BlockAccessor.MapSizeY - 1);
        for (int i = 0; i < heightMap.Length; i++)
            heightMap[i] = maxHeight;
        return heightMap;
    }
}

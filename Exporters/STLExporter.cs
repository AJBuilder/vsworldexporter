using System;
using System.Collections.Generic;
using System.IO;
using QuantumConcepts.Formats.StereoLithography;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;

namespace WorldExporter.Exporters;

public static class STLExporter
{
    public static void Export(
        IEnumerable<MeshDataWithPosition> meshes,
        BlockPos exportOrigin,
        string outputPath,
        ICoreClientAPI capi)
    {
        WorldExporterModSystem.WorldExporterChat("Processing mesh into STL facets...");

        var document = new STLDocument();
        int facetsAdded = 0;

        foreach (var meshWithPos in meshes)
        {
            MeshData mesh = meshWithPos.Mesh;
            if (mesh.mode != EnumDrawMode.Triangles)
            {
                WorldExporterModSystem.WorldExporterLog("Draw mode is not triangles");
                continue;
            }

            Vec3i worldPos = meshWithPos.WorldPosition;
            Vec3f offset = new Vec3f(
                (worldPos - exportOrigin.AsVec3i).X,
                (worldPos - exportOrigin.AsVec3i).Y,
                (worldPos - exportOrigin.AsVec3i).Z);

            try
            {
                var vertices = new Vertex[mesh.VerticesCount];
                for (int v = 0; v < mesh.VerticesCount; v++)
                {
                    vertices[v] = new Vertex(
                        mesh.xyz[v * 3] + offset.X,
                        mesh.xyz[v * 3 + 1] + offset.Y,
                        mesh.xyz[v * 3 + 2] + offset.Z);
                }

                var facets = new Facet[mesh.IndicesCount / 3];
                for (int i = 0; i < mesh.IndicesCount; i += 3)
                {
                    try
                    {
                        facets[i / 3] = new Facet(null, new Vertex[] {
                            vertices[mesh.Indices[i]],
                            vertices[mesh.Indices[i + 1]],
                            vertices[mesh.Indices[i + 2]]
                        }, 0);
                        facetsAdded++;
                    }
                    catch
                    {
                        WorldExporterModSystem.WorldExporterLog("Failed to create facet.");
                    }
                }

                document.AppendFacets(facets);
            }
            catch (Exception e)
            {
                WorldExporterModSystem.WorldExporterLog($"Failed to add facets to document: {e.Message}");
            }
        }

        WorldExporterModSystem.WorldExporterChat($"Created {facetsAdded} facets. Writing to {outputPath}...");

        using (var fs = new FileStream(outputPath, FileMode.Create, FileAccess.Write))
        {
            document.WriteText(fs);
        }

        WorldExporterModSystem.WorldExporterChat($"STL export complete: {outputPath}");
    }
}

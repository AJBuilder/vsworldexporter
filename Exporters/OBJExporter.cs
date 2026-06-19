using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using OpenTK.Graphics.OpenGL;
using SkiaSharp;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;

namespace WorldExporter.Exporters;

public static class OBJExporter
{
    public static void Export(
        IEnumerable<MeshDataWithPosition> meshes,
        BlockPos exportOrigin,
        string outputPath,
        ICoreClientAPI capi)
    {
        string baseOutputPath = Path.GetFileNameWithoutExtension(outputPath);
        string parentDir = Path.GetDirectoryName(outputPath);
        string exportDir = Path.Combine(parentDir, baseOutputPath);
        Directory.CreateDirectory(exportDir);

        // Export texture atlases up-front so they're ready for the MTL references.
        var atlasTextures = capi.BlockTextureAtlas.AtlasTextures;
        if (atlasTextures != null)
        {
            for (int i = 0; i < atlasTextures.Count; i++)
            {
                var loadedTexture = atlasTextures[i];
                if (loadedTexture == null || loadedTexture.TextureId == 0)
                {
                    WorldExporterModSystem.WorldExporterLog($"Warning: Atlas texture {i} is null or has invalid TextureId");
                    continue;
                }

                string atlasPath = Path.Combine(exportDir, $"block_atlas_{i}.png");
                try
                {
                    int width = loadedTexture.Width;
                    int height = loadedTexture.Height;
                    byte[] pixels = new byte[width * height * 4];

                    var done = new System.Threading.ManualResetEventSlim(false);
                    capi.Event.EnqueueMainThreadTask(() =>
                    {
                        GL.BindTexture(TextureTarget.Texture2D, loadedTexture.TextureId);
                        GL.GetTexImage(TextureTarget.Texture2D, 0, PixelFormat.Rgba, PixelType.UnsignedByte, pixels);
                        GL.BindTexture(TextureTarget.Texture2D, 0);
                        done.Set();
                    }, "wexporter gl download");
                    done.Wait();

                    using var bitmap = new SKBitmap(width, height, SKColorType.Rgba8888, SKAlphaType.Unpremul);
                    System.Runtime.InteropServices.Marshal.Copy(pixels, 0, bitmap.GetPixels(), pixels.Length);
                    bitmap.Encode(SKEncodedImageFormat.Png, 100).SaveTo(File.OpenWrite(atlasPath));

                    WorldExporterModSystem.WorldExporterChat($"Exported texture atlas {i} ({width}x{height})");
                }
                catch (Exception e)
                {
                    WorldExporterModSystem.WorldExporterLog($"Error exporting atlas {i}: {e.Message}");
                }
            }
        }

        var atlasInfo = TopSoilAtlasInfo.From(capi);

        // Concat order: standard passes first (enum order), then topsoil sub-objects.
        var passOrder = new[]
        {
            EnumChunkRenderPass.Opaque,
            EnumChunkRenderPass.OpaqueNoCull,
            EnumChunkRenderPass.BlendNoCull,
            EnumChunkRenderPass.Transparent,
            EnumChunkRenderPass.Liquid,
            EnumChunkRenderPass.OpaqueWaterPlant,
            EnumChunkRenderPass.Meta,
        };

        // Lazily-opened temp writers; one per standard pass, plus two for topsoil (soil/grass).
        var passWriters = new Dictionary<EnumChunkRenderPass, TempWriter>();
        TempWriter soilWriter = null;
        TempWriter grassWriter = null;
        var usedAtlases = new HashSet<int>();

        TempWriter OpenWriter(string passName, string headerLine)
        {
            string tempPath = Path.Combine(exportDir, $"_temp_{passName}.obj");
            var sw = new StreamWriter(tempPath);
            return new TempWriter
            {
                PassName = passName,
                HeaderLine = headerLine,
                TempPath = tempPath,
                Writer = sw,
                LocalVertCount = 0,
                CurrentAtlas = -1,
            };
        }

        foreach (var meshWithPos in meshes)
        {
            MeshData mesh = meshWithPos.Mesh;
            EnumChunkRenderPass pass = meshWithPos.Pass;
            int atlasNumber = meshWithPos.AtlasNumber;

            Vec3i worldPos = meshWithPos.WorldPosition;
            Vec3f chunkOffset = new Vec3f(
                (worldPos - exportOrigin.AsVec3i).X,
                (worldPos - exportOrigin.AsVec3i).Y,
                (worldPos - exportOrigin.AsVec3i).Z);

            usedAtlases.Add(atlasNumber);

            if (pass == EnumChunkRenderPass.TopSoil)
            {
                if (mesh.xyz == null || mesh.VerticesCount == 0 || mesh.Uv == null) continue;

                if (soilWriter == null) soilWriter = OpenWriter("topsoil_soil", "usemtl topsoil_soil");
                if (grassWriter == null) grassWriter = OpenWriter("topsoil_grass", "usemtl topsoil_grass");

                bool hasCustomShorts = mesh.CustomShorts?.Values != null && mesh.CustomShorts.Values.Length > 0;

                foreach (var face in TopSoilMeshProcessor.ProcessMesh(mesh))
                {
                    if (face.IsBottomFace) continue;

                    bool boundsOk = true;
                    foreach (int vertIdx in face.VertexIndices)
                    {
                        if (vertIdx * 3 + 2 >= mesh.xyz.Length || vertIdx * 2 + 1 >= mesh.Uv.Length)
                        {
                            boundsOk = false;
                            break;
                        }
                    }
                    if (!boundsOk) continue;

                    // SOIL face — vertices at base position, primary UVs.
                    foreach (int vertIdx in face.VertexIndices)
                    {
                        float x = mesh.xyz[vertIdx * 3] + chunkOffset.X;
                        float y = mesh.xyz[vertIdx * 3 + 1] + chunkOffset.Y;
                        float z = mesh.xyz[vertIdx * 3 + 2] + chunkOffset.Z;
                        soilWriter.Writer.WriteLine(FormattableString.Invariant($"v {x:F6} {y:F6} {z:F6}"));
                    }
                    foreach (int vertIdx in face.VertexIndices)
                    {
                        float u = mesh.Uv[vertIdx * 2];
                        float v = 1.0f - mesh.Uv[vertIdx * 2 + 1];
                        soilWriter.Writer.WriteLine(FormattableString.Invariant($"vt {u:F6} {v:F6}"));
                    }
                    foreach (int vertIdx in face.VertexIndices)
                    {
                        Vec3f n = TopSoilMeshProcessor.GetVertexNormal(mesh, vertIdx);
                        soilWriter.Writer.WriteLine(FormattableString.Invariant($"vn {n.X:F6} {n.Y:F6} {n.Z:F6}"));
                    }
                    int sv = soilWriter.LocalVertCount + 1;
                    soilWriter.Writer.WriteLine($"f {sv}/{sv}/{sv} {sv + 1}/{sv + 1}/{sv + 1} {sv + 2}/{sv + 2}/{sv + 2}");
                    soilWriter.LocalVertCount += 3;

                    // GRASS face — only if CustomShorts UV2 is present; otherwise the grass layer skips this face.
                    if (!hasCustomShorts) continue;

                    bool grassBoundsOk = true;
                    foreach (int vertIdx in face.VertexIndices)
                    {
                        if (vertIdx * 3 + 2 >= mesh.xyz.Length || vertIdx * 2 + 1 >= mesh.CustomShorts.Values.Length)
                        {
                            grassBoundsOk = false;
                            break;
                        }
                    }
                    if (!grassBoundsOk) continue;

                    Vec3f faceNormal = TopSoilMeshProcessor.GetVertexNormal(mesh, face.VertexIndices[0]);
                    Vec3f offset = faceNormal * WorldExporterModSystem.TopSoilGrassLayerOffset;

                    foreach (int vertIdx in face.VertexIndices)
                    {
                        float x = mesh.xyz[vertIdx * 3] + chunkOffset.X + offset.X;
                        float y = mesh.xyz[vertIdx * 3 + 1] + chunkOffset.Y + offset.Y;
                        float z = mesh.xyz[vertIdx * 3 + 2] + chunkOffset.Z + offset.Z;
                        grassWriter.Writer.WriteLine(FormattableString.Invariant($"v {x:F6} {y:F6} {z:F6}"));
                    }
                    foreach (int vertIdx in face.VertexIndices)
                    {
                        var (u, v) = TopSoilMeshProcessor.DecodeUV2(mesh, vertIdx, face.NormalY, atlasInfo);
                        v = 1.0f - v;
                        grassWriter.Writer.WriteLine(FormattableString.Invariant($"vt {u:F6} {v:F6}"));
                    }
                    foreach (int vertIdx in face.VertexIndices)
                    {
                        Vec3f n = TopSoilMeshProcessor.GetVertexNormal(mesh, vertIdx);
                        grassWriter.Writer.WriteLine(FormattableString.Invariant($"vn {n.X:F6} {n.Y:F6} {n.Z:F6}"));
                    }
                    int gv = grassWriter.LocalVertCount + 1;
                    grassWriter.Writer.WriteLine($"f {gv}/{gv}/{gv} {gv + 1}/{gv + 1}/{gv + 1} {gv + 2}/{gv + 2}/{gv + 2}");
                    grassWriter.LocalVertCount += 3;
                }
            }
            else
            {
                if (!passWriters.TryGetValue(pass, out var tw))
                {
                    tw = OpenWriter(pass.ToString().ToLower(), null);
                    passWriters[pass] = tw;
                }

                if (atlasNumber != tw.CurrentAtlas)
                {
                    tw.Writer.WriteLine($"usemtl block_atlas_{atlasNumber}");
                    tw.CurrentAtlas = atlasNumber;
                }

                for (int i = 0; i < mesh.VerticesCount; i++)
                {
                    float x = mesh.xyz[i * 3] + chunkOffset.X;
                    float y = mesh.xyz[i * 3 + 1] + chunkOffset.Y;
                    float z = mesh.xyz[i * 3 + 2] + chunkOffset.Z;
                    tw.Writer.WriteLine(FormattableString.Invariant($"v {x:F6} {y:F6} {z:F6}"));
                }
                if (mesh.Uv != null && mesh.Uv.Length >= mesh.VerticesCount * 2)
                {
                    for (int i = 0; i < mesh.VerticesCount; i++)
                    {
                        float u = mesh.Uv[i * 2];
                        float v = 1.0f - mesh.Uv[i * 2 + 1];
                        tw.Writer.WriteLine(FormattableString.Invariant($"vt {u:F6} {v:F6}"));
                    }
                }
                else
                {
                    for (int i = 0; i < mesh.VerticesCount; i++)
                        tw.Writer.WriteLine("vt 0 0");
                }
                // mesh.Normals is unused by VS — fall back to (0,1,0).
                for (int i = 0; i < mesh.VerticesCount; i++)
                    tw.Writer.WriteLine("vn 0 1 0");

                int faceBase = tw.LocalVertCount + 1;
                for (int i = 0; i < mesh.IndicesCount; i += 3)
                {
                    int v0 = faceBase + (int)mesh.Indices[i];
                    int v1 = faceBase + (int)mesh.Indices[i + 1];
                    int v2 = faceBase + (int)mesh.Indices[i + 2];
                    tw.Writer.WriteLine($"f {v0}/{v0}/{v0} {v1}/{v1}/{v1} {v2}/{v2}/{v2}");
                }
                tw.LocalVertCount += mesh.VerticesCount;
            }
        }

        // Close temp writers and concat into the final world.obj with offset fixup.
        foreach (var tw in passWriters.Values) tw.Writer.Dispose();
        soilWriter?.Writer.Dispose();
        grassWriter?.Writer.Dispose();

        string combinedObjPath = Path.Combine(exportDir, "world.obj");
        string mtlFilename = "world.mtl";
        string mtlPath = Path.Combine(exportDir, mtlFilename);

        using (var objWriter = new StreamWriter(combinedObjPath))
        {
            objWriter.WriteLine("# Exported by vsworldexporter");
            objWriter.WriteLine($"mtllib {mtlFilename}");
            objWriter.WriteLine();

            int cumulativeOffset = 0;

            foreach (var pass in passOrder)
            {
                if (!passWriters.TryGetValue(pass, out var tw)) continue;
                objWriter.WriteLine($"o {pass.ToString().ToLower()}");
                AppendTempFile(objWriter, tw, cumulativeOffset);
                cumulativeOffset += tw.LocalVertCount;
                objWriter.WriteLine();
            }

            if (soilWriter != null)
            {
                objWriter.WriteLine("o topsoil_soil");
                objWriter.WriteLine("usemtl topsoil_soil");
                AppendTempFile(objWriter, soilWriter, cumulativeOffset);
                cumulativeOffset += soilWriter.LocalVertCount;
                objWriter.WriteLine();
            }
            if (grassWriter != null)
            {
                objWriter.WriteLine("o topsoil_grass");
                objWriter.WriteLine("usemtl topsoil_grass");
                AppendTempFile(objWriter, grassWriter, cumulativeOffset);
                cumulativeOffset += grassWriter.LocalVertCount;
                objWriter.WriteLine();
            }
        }

        WorldExporterModSystem.WorldExporterChat($"OBJ export complete: {exportDir}");

        // Delete temp files now that they've been concatenated.
        foreach (var tw in passWriters.Values) File.Delete(tw.TempPath);
        if (soilWriter != null) File.Delete(soilWriter.TempPath);
        if (grassWriter != null) File.Delete(grassWriter.TempPath);

        // Write the MTL file.
        using (var mtlWriter = new StreamWriter(mtlPath))
        {
            mtlWriter.WriteLine("# Material exported by vsworldexporter");
            mtlWriter.WriteLine();

            foreach (int atlasNum in usedAtlases.OrderBy(x => x))
            {
                mtlWriter.WriteLine($"newmtl block_atlas_{atlasNum}");
                mtlWriter.WriteLine("Ka 1.000000 1.000000 1.000000");
                mtlWriter.WriteLine("Kd 1.000000 1.000000 1.000000");
                mtlWriter.WriteLine("Ks 0.000000 0.000000 0.000000");
                mtlWriter.WriteLine("d 1.0");
                mtlWriter.WriteLine("illum 2");
                mtlWriter.WriteLine($"map_Kd block_atlas_{atlasNum}.png");
                mtlWriter.WriteLine($"map_d block_atlas_{atlasNum}.png");
                mtlWriter.WriteLine();
            }

            if (usedAtlases.Count > 0)
            {
                int firstAtlas = usedAtlases.OrderBy(x => x).First();
                foreach (string topsoilMat in new[] { "topsoil_soil", "topsoil_grass" })
                {
                    mtlWriter.WriteLine($"newmtl {topsoilMat}");
                    mtlWriter.WriteLine("Ka 1.000000 1.000000 1.000000");
                    mtlWriter.WriteLine("Kd 1.000000 1.000000 1.000000");
                    mtlWriter.WriteLine("Ks 0.000000 0.000000 0.000000");
                    mtlWriter.WriteLine("d 1.0");
                    mtlWriter.WriteLine("illum 2");
                    mtlWriter.WriteLine($"map_Kd block_atlas_{firstAtlas}.png");
                    mtlWriter.WriteLine($"map_d block_atlas_{firstAtlas}.png");
                    mtlWriter.WriteLine();
                }
            }
        }

    }

    private class TempWriter
    {
        public string PassName;
        public string HeaderLine;
        public string TempPath;
        public StreamWriter Writer;
        public int LocalVertCount;
        public int CurrentAtlas;
    }

    // Copy a temp file's contents into the final writer, adding `offset` to every face-line vertex index.
    // Face line format is `f v0/vt0/vn0 v1/vt1/vn1 v2/vt2/vn2`; v/vt/vn always advance together in this exporter.
    private static void AppendTempFile(StreamWriter dest, TempWriter tw, int offset)
    {
        var sb = new StringBuilder();
        using var reader = new StreamReader(tw.TempPath);
        string line;
        while ((line = reader.ReadLine()) != null)
        {
            if (line.Length >= 2 && line[0] == 'f' && line[1] == ' ')
            {
                sb.Clear();
                sb.Append('f');
                var parts = line.Split(' ');
                for (int p = 1; p < parts.Length; p++)
                {
                    sb.Append(' ');
                    var triple = parts[p].Split('/');
                    sb.Append(int.Parse(triple[0]) + offset);
                    sb.Append('/');
                    sb.Append(int.Parse(triple[1]) + offset);
                    sb.Append('/');
                    sb.Append(int.Parse(triple[2]) + offset);
                }
                dest.WriteLine(sb.ToString());
            }
            else
            {
                dest.WriteLine(line);
            }
        }
    }
}

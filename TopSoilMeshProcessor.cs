using System.Collections.Generic;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;

namespace WorldExporter;

public struct TopSoilFace
{
    public int[] VertexIndices;
    public int SoilTextureId;
    public int GrassTextureId;
    public bool IsTopFace;
    public bool IsBottomFace;
    public float NormalY;
}

public struct TopSoilAtlasInfo
{
    public float BlockTextureSizeX;
    public float BlockTextureSizeY;
    public float SubpixelPaddingX;
    public float SubpixelPaddingY;

    public static TopSoilAtlasInfo From(ICoreClientAPI capi)
    {
        var atlas = capi.BlockTextureAtlas;
        int texturePixelSize = capi.Render.TextureSize;
        return new TopSoilAtlasInfo
        {
            BlockTextureSizeX = (float)texturePixelSize / atlas.Size.Width,
            BlockTextureSizeY = (float)texturePixelSize / atlas.Size.Height,
            SubpixelPaddingX = atlas.SubPixelPaddingX,
            SubpixelPaddingY = atlas.SubPixelPaddingY
        };
    }
}

public static class TopSoilMeshProcessor
{
    public static List<TopSoilFace> ProcessMesh(MeshData mesh)
    {
        var faces = new List<TopSoilFace>();

        if (mesh == null || mesh.IndicesCount == 0)
        {
            WorldExporterModSystem.WorldExporterLog("ProcessMesh: empty mesh");
            return faces;
        }

        for (int i = 0; i < mesh.IndicesCount; i += 3)
        {
            int vi0 = (int)mesh.Indices[i];
            int vi1 = (int)mesh.Indices[i + 1];
            int vi2 = (int)mesh.Indices[i + 2];

            float normalY = GetVertexNormalY(mesh, vi0);

            int faceTextureIndex = i / 12;
            if (faceTextureIndex >= mesh.TextureIndicesCount)
                faceTextureIndex = mesh.TextureIndicesCount > 0 ? mesh.TextureIndicesCount - 1 : 0;

            int soilTextureId = 0;
            if (mesh.TextureIds != null && mesh.TextureIndices != null && faceTextureIndex < mesh.TextureIndicesCount)
            {
                byte textureIndexRef = mesh.TextureIndices[faceTextureIndex];
                if (textureIndexRef < mesh.TextureIds.Length)
                    soilTextureId = mesh.TextureIds[textureIndexRef];
            }

            faces.Add(new TopSoilFace
            {
                VertexIndices = new[] { vi0, vi1, vi2 },
                SoilTextureId = soilTextureId,
                GrassTextureId = soilTextureId,
                IsTopFace = normalY > 0.5f,
                IsBottomFace = normalY < -0.5f,
                NormalY = normalY
            });
        }

        return faces;
    }

    public static (float u, float v) DecodeUV2(MeshData mesh, int vertexIndex, float normalY, TopSoilAtlasInfo atlas)
    {
        if (mesh.CustomShorts?.Values == null || vertexIndex * 2 + 1 >= mesh.CustomShorts.Values.Length)
            return (0, 0);

        ushort unsignedU = (ushort)mesh.CustomShorts.Values[vertexIndex * 2];
        ushort unsignedV = (ushort)mesh.CustomShorts.Values[vertexIndex * 2 + 1];

        bool isU2 = (unsignedU & 1) == 1;
        bool isV2 = (unsignedV & 1) == 1;

        float uNormalized = unsignedU / 65536.0f;
        float vNormalized = unsignedV / 65536.0f;

        float uvEpsilon = 1.0f / 32768.0f;
        float u = uNormalized * 2.0f - (isU2 ? (uvEpsilon + atlas.SubpixelPaddingX * 2.0f) : 0);
        float v = vNormalized * 2.0f - (isV2 ? (uvEpsilon + atlas.SubpixelPaddingY * 2.0f) : 0);

        if (normalY > 0.5f)
            u += atlas.BlockTextureSizeX;

        return (u, v);
    }

    public static Vec3f GetVertexNormal(MeshData mesh, int vertexIndex)
    {
        if (mesh.Flags != null && vertexIndex < mesh.Flags.Length)
        {
            float[] normal = new float[3];
            VertexFlags.UnpackNormal(mesh.Flags[vertexIndex], normal);
            return new Vec3f(normal[0], normal[1], normal[2]);
        }
        return new Vec3f(0, 1, 0);
    }

    private static float GetVertexNormalY(MeshData mesh, int vertexIndex)
    {
        if (mesh.Flags != null && vertexIndex < mesh.Flags.Length)
        {
            float[] normal = new float[3];
            VertexFlags.UnpackNormal(mesh.Flags[vertexIndex], normal);
            return normal[1];
        }
        return 0;
    }
}

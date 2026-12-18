using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using UnityEngine;
using Object = UnityEngine.Object;

namespace HalfGripSantasWorkshop
{
	/// <summary>Reads the compact mesh format shared by the truck, Yeti and village exports.</summary>
	internal static class PackedMesh
	{
		internal static (Mesh mesh, Material[] materials) ReadMesh(string name, string model, Material[] palette,
			float scale, List<Object> assets, Matrix4x4[] bindposes = null, bool keepReadable = false)
		{
			using BinaryReader reader = Open(model);
			int count = reader.ReadUInt16();
			Vector3[] vertices = new Vector3[count];
			Vector3[] normals = new Vector3[count];
			Vector2[] uv = new Vector2[count];
			for (int i = 0; i < count; i++)
			{
				vertices[i] = ReadVector(reader) * scale;
				normals[i] = ReadVector(reader);
				uv[i] = new Vector2(reader.ReadSingle(), reader.ReadSingle());
			}

			Mesh mesh = new Mesh { name = name, hideFlags = HideFlags.HideAndDontSave };
			assets.Add(mesh);
			mesh.vertices = vertices;
			mesh.normals = normals;
			mesh.uv = uv;
			if (bindposes != null)
			{
				BoneWeight[] weights = new BoneWeight[count];
				for (int i = 0; i < count; i++)
				{
					weights[i] = new BoneWeight
					{
						boneIndex0 = reader.ReadByte(), boneIndex1 = reader.ReadByte(),
						boneIndex2 = reader.ReadByte(), boneIndex3 = reader.ReadByte(),
						weight0 = reader.ReadSingle(), weight1 = reader.ReadSingle(),
						weight2 = reader.ReadSingle(), weight3 = reader.ReadSingle(),
					};
				}
				mesh.boneWeights = weights;
				mesh.bindposes = bindposes;
			}
			mesh.subMeshCount = reader.ReadByte();
			Material[] materials = new Material[mesh.subMeshCount];
			for (int sub = 0; sub < materials.Length; sub++)
			{
				materials[sub] = palette[reader.ReadByte()];
				int[] triangles = new int[reader.ReadUInt16()];
				for (int i = 0; i < triangles.Length; i++)
				{
					triangles[i] = reader.ReadUInt16();
				}
				mesh.SetTriangles(triangles, sub, false);
			}
			mesh.RecalculateBounds();
			mesh.UploadMeshData(!keepReadable);
			return (mesh, materials);
		}

		internal static BinaryReader Open(string model) => new BinaryReader(
			new DeflateStream(new MemoryStream(Convert.FromBase64String(model)), CompressionMode.Decompress));

		private static Vector3 ReadVector(BinaryReader reader) => new Vector3(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
	}
}

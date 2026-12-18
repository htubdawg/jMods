using System.Collections.Generic;
using UnityEngine;
using Object = UnityEngine.Object;

namespace HalfGripSantasWorkshop
{
	/// <summary>Tests gun rays against the posed art without making the driving colliders follow every visual detail.</summary>
	internal sealed class ShotSurface
	{
		private readonly Transform frame;
		private readonly Bounds bounds;
		private readonly int[] triangles;
		private readonly List<Vector3> vertices;
		private readonly SkinnedMeshRenderer skin;
		private readonly Mesh baked;
		private bool poseChanged = true;

		internal ShotSurface(Transform frame, Mesh mesh, List<Object> assets, SkinnedMeshRenderer skin = null)
		{
			this.frame = frame;
			this.skin = skin;
			bounds = skin == null ? mesh.bounds : skin.localBounds;
			triangles = mesh.triangles;
			vertices = new List<Vector3>(mesh.vertexCount);
			if (skin == null)
			{
				mesh.GetVertices(vertices);
				mesh.UploadMeshData(true);
			}
			else
			{
				baked = new Mesh { name = mesh.name + " shot pose" };
				assets.Add(baked);
			}
		}

		internal void InvalidatePose() => poseChanged = true;

		internal bool Hit(Ray worldRay, ref float best)
		{
			var ray = new Ray(frame.InverseTransformPoint(worldRay.origin), frame.InverseTransformDirection(worldRay.direction));
			if (!bounds.IntersectRay(ray, out float entry) || entry >= best)
			{
				return false;
			}
			if (skin != null && poseChanged)
			{
				skin.BakeMesh(baked);
				baked.GetVertices(vertices);
				poseChanged = false;
			}

			float before = best;
			for (int i = 0; i < triangles.Length; i += 3)
			{
				TestTriangle(ray.origin, ray.direction, vertices[triangles[i]], vertices[triangles[i + 1]], vertices[triangles[i + 2]], ref best);
			}
			return best < before;
		}

		/// <summary>Use both sides so the thin door liner and its edges can shield the bay at glancing angles.</summary>
		internal static void TestTriangle(Vector3 origin, Vector3 direction, Vector3 a, Vector3 b, Vector3 c, ref float best)
		{
			Vector3 ab = b - a, ac = c - a;
			Vector3 p = Vector3.Cross(direction, ac);
			float determinant = Vector3.Dot(ab, p);
			if (Mathf.Abs(determinant) < 0.00001f)
			{
				return;
			}
			float inverse = 1f / determinant;
			Vector3 offset = origin - a;
			float u = Vector3.Dot(offset, p) * inverse;
			Vector3 q = Vector3.Cross(offset, ab);
			float v = Vector3.Dot(direction, q) * inverse;
			float distance = Vector3.Dot(ac, q) * inverse;
			if (u >= 0f && v >= 0f && u + v <= 1f && distance >= 0f && distance < best)
			{
				best = distance;
			}
		}
	}
}

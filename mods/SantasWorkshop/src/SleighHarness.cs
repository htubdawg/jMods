// From htubdawg/HalfGripOpenWorld@e3abf22fee80d1deac9aeefc391f863dfa99f1fa:OpenWorld/src/SleighHarness.cs.
using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace HalfGripSantasWorkshop
{
	/// <summary>Reins, bridles and traces are batched into a few small meshes. Their ends stay on the galloping bones.</summary>
	internal sealed class SleighHarness
	{
		private const int Sides = 5;
		private readonly Vector3[] controls = new Vector3[7], samples = new Vector3[25];
		private readonly Rope reins, traces;
		private static readonly Bounds HarnessBounds = new Bounds(P(0f, 0.8f, 4.5f),
			new Vector3(10f, 13f, 36f));

		internal SleighHarness(Transform rig, Transform[][] deer, Shader lit, List<UnityEngine.Object> owned)
		{
			if (deer.Length != 5)
			{
				throw new ArgumentException("The harness requires two pairs and a lead deer.", nameof(deer));
			}
			Material leather = SleighAssets.Lit(lit, owned, "Leather harness", new Color(0.29f, 0.15f, 0.078f), 0.21f);
			Material brass = SleighAssets.Lit(lit, owned, "Brass harness rings", new Color(0.55f, 0.35f, 0.14f), 0.37f);
			reins = new Rope(rig, SleighAssets.Lit(lit, owned, "Red driving reins", new Color(0.53f, 0.11f, 0.13f), 0.25f), owned);
			traces = new Rope(rig, leather, owned);
			BuildFittings(rig, deer, leather, brass, owned);
		}

		internal void Draw(Transform rig, Vector3[] hooks, Transform[][] deer, float flight)
		{
			reins.Begin();
			traces.Begin();
			for (int side = -1; side <= 1; side += 2)
			{
				controls[0] = hooks[(side + 1) / 2];
				controls[1] = P(-side * 0.39f, 1.63f, 1.60f);
				controls[2] = P(-side * 0.46f, 1.51f, 1.98f);
				controls[3] = P(-side * 0.52f, 1f, 2.96f);
				controls[4] = P(-side * 0.44f, 0.96f, 4.85f);
				controls[5] = P(-side * 0.40f, 1.09f, 6.68f);
				controls[6] = Bit(rig, deer[4], side);
				for (int i = 0; i < samples.Length; i++)
				{
					int segment = Mathf.Min(i / 4, 5);
					float t = i * 0.25f - segment;
					Vector3 a = controls[Mathf.Max(0, segment - 1)], b = controls[segment];
					Vector3 c = controls[segment + 1], d = controls[Mathf.Min(6, segment + 2)];
					samples[i] = b + 0.5f * t * (c - a + t * (2f * a - 5f * b + 4f * c - d + t * (3f * b - a - 3f * c + d)));
					float u = i / 24f;
					samples[i].y += 0.11f * Mathf.Sin(flight * 5.5f - 11f * u + side) * Mathf.Sin(Mathf.PI * u);
				}
				reins.Add(samples, 25, 0.0693f);
				int rear = (1 - side) / 2, front = rear + 2;
				Vector3 rearSplit = samples[12], frontSplit = samples[18];
				Link(reins, rearSplit, Bit(rig, deer[rear], -side), 0.13f, 0.052f);
				Link(reins, frontSplit, Bit(rig, deer[front], -side), 0.13f, 0.052f);
				Link(traces, P(-side * 0.72f, 0.48f, 1.03f), Collar(rig, deer[rear], side), 0.13f, 0.074f);
				Link(traces, Collar(rig, deer[rear], side), Collar(rig, deer[front], side), 0.17f, 0.074f);
				Link(traces, Collar(rig, deer[front], -side), Collar(rig, deer[4], side), 0.17f, 0.074f);
			}
			reins.Upload();
			traces.Upload();
		}

		/// <summary>The nosebands and collars move rigidly with their bones, with one draw per material for the team.</summary>
		private void BuildFittings(Transform rig, Transform[][] deer, Material leather, Material brass, List<UnityEngine.Object> owned)
		{
			var bones = new Transform[deer.Length * 2];
			for (int i = 0; i < deer.Length; i++)
			{
				bones[i * 2] = deer[i][5];
				bones[i * 2 + 1] = deer[i][2];
			}
			var straps = new Rope(rig, leather, owned, bones);
			var rings = new Rope(rig, brass, owned, bones);
			for (int k = 0; k < bones.Length; k++)
			{
				bool head = k % 2 == 0;
				for (int i = 0; i <= 12; i++)
				{
					float a = i * Mathf.PI / 6f;
					float c = Mathf.Cos(a), s = Mathf.Sin(a);
					samples[i] = head ? P(c * 0.082f, s * 0.083f - 0.021f, 0.178f + s * 0.027f)
						: P(c * 0.166f, s * 0.29f - 0.087f, 0.02f - s * 0.09f);
				}
				straps.Add(samples, 13, head ? 0.048f : 0.065f, k);
				for (int side = -1; side <= 1; side += 2)
				{
					Vector3 centre = head ? BitPoint(side) : CollarPoint(side);
					float radius = head ? 0.027f : 0.035f;
					for (int i = 0; i <= 8; i++)
					{
						float angle = i * Mathf.PI / 4f;
						samples[i] = centre + P(0f, radius * Mathf.Cos(angle), radius * Mathf.Sin(angle));
					}
					rings.Add(samples, 9, 0.021f, k);
				}
			}
			straps.Upload();
			rings.Upload();
		}

		private void Link(Rope rope, Vector3 a, Vector3 b, float sag, float radius)
		{
			for (int i = 0; i <= 6; i++)
			{
				float u = i / 6f;
				samples[i] = Vector3.Lerp(a, b, u) - Vector3.up * (4f * u * (1f - u) * sag);
			}
			rope.Add(samples, 7, radius);
		}

		private static Vector3 P(float x, float y, float z) => new Vector3(-x, y, z) * 3.3f;
		private static Vector3 Local(Transform rig, Transform bone, Vector3 point) => rig.InverseTransformPoint(bone.TransformPoint(point));
		private static Vector3 BitPoint(int side) => P(-side * 0.077f, -0.021f, 0.178f);
		private static Vector3 CollarPoint(int side) => P(-side * 0.162f, -0.087f, 0.02f);
		private static Vector3 Bit(Transform rig, Transform[] bones, int side) => Local(rig, bones[5], BitPoint(side));
		private static Vector3 Collar(Transform rig, Transform[] bones, int side) => Local(rig, bones[2], CollarPoint(side));

		private sealed class Rope
		{
			private static readonly Vector2[] Ring = { new Vector2(1f, 0f), new Vector2(0.309f, 0.951f),
				new Vector2(-0.809f, 0.588f), new Vector2(-0.809f, -0.588f), new Vector2(0.309f, -0.951f) };
			private readonly Mesh mesh;
			private readonly List<int> triangles = new List<int>();
			private readonly List<Vector3> vertices = new List<Vector3>(), normals = new List<Vector3>();
			private readonly Matrix4x4[] boneToRig;
			private readonly List<BoneWeight> weights;
			private bool topologyReady;

			internal Rope(Transform parent, Material material, List<UnityEngine.Object> owned, Transform[] bones = null)
			{
				GameObject go = new GameObject(material.name);
				go.transform.SetParent(parent, false);
				mesh = new Mesh { name = material.name, bounds = HarnessBounds };
				owned.Add(mesh);
				Renderer renderer;
				if (bones == null)
				{
					mesh.MarkDynamic();
					go.AddComponent<MeshFilter>().sharedMesh = mesh;
					renderer = go.AddComponent<MeshRenderer>();
				}
				else
				{
					boneToRig = new Matrix4x4[bones.Length];
					var bindPoses = new Matrix4x4[bones.Length];
					for (int i = 0; i < bones.Length; i++)
					{
						boneToRig[i] = parent.worldToLocalMatrix * bones[i].localToWorldMatrix;
						bindPoses[i] = boneToRig[i].inverse;
					}
					weights = new List<BoneWeight>();
					mesh.bindposes = bindPoses;
					var skinned = go.AddComponent<SkinnedMeshRenderer>();
					skinned.sharedMesh = mesh;
					skinned.rootBone = parent;
					skinned.bones = bones;
					skinned.localBounds = HarnessBounds;
					renderer = skinned;
				}
				renderer.sharedMaterial = material;
				renderer.shadowCastingMode = ShadowCastingMode.Off;
			}

			internal void Begin()
			{
				vertices.Clear();
				normals.Clear();
			}

			internal void Add(Vector3[] path, int count, float radius, int bone = -1)
			{
				int first = vertices.Count;
				Matrix4x4 toRig = bone >= 0 ? boneToRig[bone] : Matrix4x4.identity;
				if (bone >= 0) radius /= toRig.MultiplyVector(Vector3.right).magnitude;
				for (int i = 0; i < count; i++)
				{
					Vector3 axis = (path[Mathf.Min(i + 1, count - 1)] - path[Mathf.Max(i - 1, 0)]).normalized;
					Vector3 a = Vector3.Cross(axis, Mathf.Abs(axis.y) > 0.95f ? Vector3.right : Vector3.up).normalized;
					Vector3 b = Vector3.Cross(axis, a);
					for (int k = 0; k < Sides; k++)
					{
						Vector3 n = a * Ring[k].x + b * Ring[k].y;
						Vector3 point = path[i] + n * radius;
						normals.Add(bone >= 0 ? toRig.MultiplyVector(n).normalized : n);
						vertices.Add(bone >= 0 ? toRig.MultiplyPoint3x4(point) : point);
						if (bone >= 0) weights.Add(new BoneWeight { boneIndex0 = bone, weight0 = 1f });
						if (topologyReady || i == count - 1) continue;
						int v = first + i * Sides + k, next = first + i * Sides + (k + 1) % Sides;
						triangles.Add(v);
						triangles.Add(next);
						triangles.Add(v + Sides);
						triangles.Add(next);
						triangles.Add(next + Sides);
						triangles.Add(v + Sides);
					}
				}
			}

			internal void Upload()
			{
				mesh.SetVertices(vertices);
				mesh.SetNormals(normals);
				if (!topologyReady)
				{
					mesh.SetTriangles(triangles, 0, false);
					triangles.Clear();
					topologyReady = true;
					mesh.bounds = HarnessBounds;
					if (weights != null)
					{
						mesh.boneWeights = weights.ToArray();
						mesh.UploadMeshData(true);
					}
				}
			}
		}
	}
}

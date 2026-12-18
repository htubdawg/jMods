using System;
using System.Collections.Generic;
using UnityEngine;
using Object = UnityEngine.Object;

namespace HalfGripSantasWorkshop
{
	/// <summary>Shares the winter buck mesh and materials across every rescue team in a run.</summary>
	internal sealed class ReindeerTeam : IDisposable
	{
		// Buck rig, mirrored mesh and winter palette adapted from OpenWorld/src/Deer.cs;
		// gather/extend animation from OpenWorld/src/SantaFlyover.cs at
		// e3abf22fee80d1deac9aeefc391f863dfa99f1fa in htubdawg/HalfGripOpenWorld.
		private const float Scale = 3.3f;
		private readonly List<Object> assets = new List<Object>();
		private readonly Vector3[] offsets = new Vector3[DeerModel.BoneNames.Length];
		private readonly Quaternion[] gather, extend;
		private readonly Mesh buck;
		private readonly Material[] materials;
		private readonly Material leather;

		internal ReindeerTeam(Shader shader)
		{
			try
			{
				buck = BuildBuck();
				gather = Pose("gather");
				extend = Pose("extend");
				var coat = Palette("Winter coat", DeerModel.Winter);
				var antlers = Palette("Antler gradient", new[] { 0x49392A, 0x8A7656, 0xD6C9AA, 0xE6DCC6 });
				materials = new[] { Paint(shader, coat.name, Color.white, coat), Paint(shader, antlers.name, Color.white, antlers) };
				leather = Paint(shader, "Tow traces", new Color32(143, 71, 42, 255));
			}
			catch
			{
				Dispose();
				throw;
			}
		}

		internal Flight Launch(Transform parent) => new Flight(this, parent);

		internal Transform[] AddBuck(Transform parent, Vector3 position, float size)
		{
			Transform deer = Child("Winter buck", parent);
			deer.localPosition = position;
			deer.localScale = Vector3.one * size;
			var skeleton = new Transform[offsets.Length];
			for (int bone = 0; bone < skeleton.Length; bone++)
			{
				int preceding = DeerModel.BoneParents[bone];
				skeleton[bone] = Child(DeerModel.BoneNames[bone], preceding < 0 ? deer : skeleton[preceding]);
				skeleton[bone].localPosition = offsets[bone];
			}
			var renderer = deer.gameObject.AddComponent<SkinnedMeshRenderer>();
			renderer.sharedMesh = buck;
			renderer.bones = skeleton;
			renderer.rootBone = skeleton[0];
			renderer.sharedMaterials = materials;
			renderer.localBounds = new Bounds(new Vector3(0f, 0f, 0.6f), new Vector3(4f, 7.4f, 9f));
			renderer.quality = SkinQuality.Bone4;
			return skeleton;
		}

		internal void Gallop(Transform[] rig, float strideTime, float offset)
		{
			float phase = strideTime * 1.74f * 2f * Mathf.PI + offset;
			float blend = 0.5f - 0.5f * Mathf.Cos(phase);
			for (int bone = 0; bone < rig.Length; bone++)
			{
				rig[bone].localRotation = Quaternion.Slerp(gather[bone], extend[bone], blend);
			}
			rig[0].localPosition = offsets[0] + Vector3.up * (0.115f * Scale * Mathf.Max(0f, Mathf.Sin(phase - 0.6f)));
		}

		private static Transform Child(string name, Transform parent)
		{
			var child = new GameObject(name).transform;
			child.SetParent(parent, false);
			return child;
		}

		private Mesh BuildBuck()
		{
			var bind = new Vector3[offsets.Length];
			var bindPoses = new Matrix4x4[bind.Length];
			for (int bone = 0; bone < bind.Length; bone++)
			{
				int parent = DeerModel.BoneParents[bone];
				offsets[bone] = Mirrored(DeerModel.BoneOffsets, bone) * Scale;
				bind[bone] = parent < 0 ? offsets[bone] : bind[parent] + offsets[bone];
				bindPoses[bone] = Matrix4x4.Translate(-bind[bone]);
			}

			int body = DeerModel.Region.Length;
			int count = body + DeerModel.AntlerShade.Length;
			var vertices = new Vector3[count];
			var normals = new Vector3[count];
			var uv = new Vector2[count];
			var weights = new BoneWeight[count];
			for (int i = 0; i < body; i++)
			{
				vertices[i] = Mirrored(DeerModel.Positions, i) * Scale;
				normals[i] = Mirrored(DeerModel.Normals, i);
				uv[i] = new Vector2((DeerModel.Region[i] + 0.5f) / DeerModel.Winter.Length, 0.5f);
				int b = i * 4;
				float w0 = DeerModel.BoneWeight[b], w1 = DeerModel.BoneWeight[b + 1];
				float w2 = DeerModel.BoneWeight[b + 2], w3 = DeerModel.BoneWeight[b + 3];
				float sum = w0 + w1 + w2 + w3;
				weights[i] = sum > 0f ? new BoneWeight
				{
					boneIndex0 = DeerModel.BoneIndex[b], weight0 = w0 / sum,
					boneIndex1 = DeerModel.BoneIndex[b + 1], weight1 = w1 / sum,
					boneIndex2 = DeerModel.BoneIndex[b + 2], weight2 = w2 / sum,
					boneIndex3 = DeerModel.BoneIndex[b + 3], weight3 = w3 / sum,
				} : new BoneWeight { weight0 = 1f };
			}
			for (int i = 0; i < count - body; i++)
			{
				int index = i + body;
				vertices[index] = Mirrored(DeerModel.AntlerPositions, i) * Scale;
				normals[index] = Mirrored(DeerModel.AntlerNormals, i);
				uv[index] = new Vector2(DeerModel.AntlerShade[i], 0.5f);
				weights[index] = new BoneWeight { boneIndex0 = DeerModel.AntlerBone, weight0 = 1f };
			}

			var mesh = new Mesh { name = "Workshop winter buck" };
			assets.Add(mesh);
			mesh.vertices = vertices;
			mesh.normals = normals;
			mesh.uv = uv;
			mesh.boneWeights = weights;
			mesh.bindposes = bindPoses;
			mesh.subMeshCount = 2;
			mesh.SetTriangles(ReverseWinding(DeerModel.Triangles, 0), 0);
			mesh.SetTriangles(ReverseWinding(DeerModel.AntlerTriangles, body), 1);
			mesh.RecalculateBounds();
			return mesh;
		}

		private static Vector3 Mirrored(float[] values, int index) =>
			new Vector3(-values[index * 3], values[index * 3 + 1], values[index * 3 + 2]);

		private static int[] ReverseWinding(ushort[] source, int offset)
		{
			var result = new int[source.Length];
			for (int i = 0; i < result.Length; i += 3)
			{
				result[i] = source[i] + offset;
				result[i + 1] = source[i + 2] + offset;
				result[i + 2] = source[i + 1] + offset;
			}
			return result;
		}

		private Quaternion[] Pose(string name)
		{
			var rotations = new Quaternion[offsets.Length];
			int start = Array.IndexOf(DeerModel.PoseNames, name) * rotations.Length;
			for (int i = 0; i < rotations.Length; i++)
			{
				Vector3 angle = Mirrored(DeerModel.Poses, start + i) * -Mathf.Rad2Deg;
				rotations[i] = Quaternion.AngleAxis(angle.x, Vector3.right) *
					Quaternion.AngleAxis(angle.y, Vector3.up) * Quaternion.AngleAxis(angle.z, Vector3.forward);
			}
			return rotations;
		}

		private Texture2D Palette(string name, int[] colors)
		{
			var texture = new Texture2D(colors.Length, 1, TextureFormat.RGBA32, false)
			{
				name = name, filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp,
			};
			assets.Add(texture);
			for (int i = 0; i < colors.Length; i++)
			{
				int c = colors[i];
				texture.SetPixel(i, 0, new Color32((byte)(c >> 16), (byte)(c >> 8), (byte)c, 255));
			}
			texture.Apply(false, true);
			return texture;
		}

		private Material Paint(Shader shader, string name, Color color, Texture2D texture = null)
		{
			var material = new Material(shader) { name = name, color = color };
			assets.Add(material);
			if (texture != null)
			{
				material.mainTexture = texture;
			}
			return material;
		}

		public void Dispose()
		{
			foreach (Object asset in assets)
			{
				Object.Destroy(asset);
			}
			assets.Clear();
		}

		internal sealed class Flight
		{
			private readonly ReindeerTeam model;
			private readonly Transform root;
			private readonly Transform[][] bones = new Transform[2][];
			private readonly LineRenderer[] traces = new LineRenderer[2];
			private readonly Vector3[] previousBucks = new Vector3[2];
			private (float Lead, float Lift, float LiftSpeed) clearance;
			private Vector3 previousForward;
			private bool drawn;
			private Vector3 departurePosition;
			private Quaternion departureHeading;
			private float departureStride;

			internal Flight(ReindeerTeam model, Transform parent)
			{
				this.model = model;
				root = Child("Reindeer rescue", parent);
				try
				{
					for (int i = 0; i < bones.Length; i++)
					{
						bones[i] = model.AddBuck(root, TowClearance.BuckOffset(i), 1.06f);

						var rope = traces[i] = Child("Leather trace", root).gameObject.AddComponent<LineRenderer>();
						rope.sharedMaterial = model.leather;
						rope.useWorldSpace = false;
						rope.positionCount = 3;
						rope.widthMultiplier = 0.13f;
						rope.generateLightingData = true;
					}
				}
				catch
				{
					Destroy();
					throw;
				}
			}

			internal void SetDeparturePose(Vector3 position, Quaternion heading, float stride)
			{
				departurePosition = position;
				departureHeading = heading;
				departureStride = stride;
			}

			internal void DrawDeparture(IReadOnlyList<TowClearance.Vehicle> vehicles, float dt) =>
				Draw(departurePosition, departureHeading, departureStride, false, vehicles, dt);

			internal void Draw(Vector3 position, Quaternion heading, float strideTime, bool attached,
				IReadOnlyList<TowClearance.Vehicle> vehicles, float dt)
			{
				root.SetPositionAndRotation(position, heading);
				if (attached)
				{
					// Keep the traces on the tilted bumper without magnifying the car's pitch across the length of the traces.
					heading = Quaternion.LookRotation(Vector3.ProjectOnPlane(heading * Vector3.forward, Vector3.up));
				}
				Vector3 right = heading * Vector3.right, up = heading * Vector3.up, forward = heading * Vector3.forward;
				Span<(TowClearance.Box Bounds, Vector3 Velocity)> bucks = stackalloc (TowClearance.Box, Vector3)[2];
				for (int i = 0; i < bones.Length; i++)
				{
					Vector3 nominal = position + heading * TowClearance.BuckOffset(i);
					Vector3 velocity = drawn && dt > 0f ? Vector3.ClampMagnitude((nominal - previousBucks[i]) / dt, 500f) : Vector3.zero;
					previousBucks[i] = nominal;
					bucks[i] = (TowClearance.Buck(nominal, right, up, forward), velocity);
				}
				Vector3 forwardRate = drawn && dt > 0f ? (forward - previousForward) / dt : Vector3.zero;
				clearance = TowClearance.Place(bucks, vehicles, forward, forwardRate, clearance, dt, attached, firstFrame: !drawn);
				previousForward = forward;
				Vector3 clearanceOffset = forward * clearance.Lead + Vector3.up * clearance.Lift;
				for (int i = 0; i < bones.Length; i++)
				{
					Transform[] rig = bones[i];
					rig[0].parent.SetPositionAndRotation(previousBucks[i] + clearanceOffset, heading);
					model.Gallop(rig, strideTime, i == 0 ? 0.32f : 2.71f);

					var rope = traces[i];
					rope.enabled = attached;
					if (attached)
					{
						Vector3 bumper = new Vector3(i == 0 ? -1.45f : 1.45f, 0f, 6f);
						Vector3 collar = root.InverseTransformPoint(rig[2].TransformPoint(0f, -0.35f, 0.04f));
						rope.SetPosition(0, bumper);
						rope.SetPosition(1, (bumper + collar) * 0.5f - Vector3.up * 0.55f);
						rope.SetPosition(2, collar);
					}
				}
				drawn = true;
			}

			internal void Destroy() => Object.Destroy(root.gameObject);
		}
	}
}

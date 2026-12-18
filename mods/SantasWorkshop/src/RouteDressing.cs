using System;
using System.Collections.Generic;
using UnityEngine.Rendering;
using UnityEngine;
using Object = UnityEngine.Object;

namespace HalfGripSantasWorkshop
{
	/// <summary>Builds <see cref="DressingPlan"/> in the scene from the shared Village and Arctic kits.</summary>
	internal static class RouteDressing
	{
		internal static VillageAssets Place(Transform course, Shader shader)
		{
			VillageAssets kit = null;
			try
			{
				kit = VillageAssets.Create(course, shader);
				kit.gameObject.name = "Route dressing";
				int solid = 0;
				var lamps = new List<Placement>();
				foreach (Placement piece in DressingPlan.Placements)
				{
					if (piece.Piece == Scenery.StreetLamp)
					{
						lamps.Add(piece);
						continue;
					}
					Transform prop = Add(kit, piece);
					prop.localScale = Vector3.one * piece.Scale;
					if (piece.Solid)
					{
						AddCollider(prop, piece.Piece);
						solid++;
					}
				}
				PlaceLamps(kit, lamps, shader);
				Mod.Info($"Dressed the Workshop roads with {DressingPlan.Placements.Count} pieces ({solid} solid, {lamps.Count} street lamps).");
				return kit;
			}
			catch (Exception e)
			{
				// Scenery is optional: the chase still runs on bare snow.
				if (kit != null)
				{
					kit.gameObject.SetActive(false);
					Object.Destroy(kit.gameObject);
				}
				Mod.Log.LogWarning("Could not dress the Santa's Workshop roads: " + e);
				return null;
			}
		}

		/// <summary>
		/// Open World's decorated street lamps as one mesh: coloured parts from a point-filtered palette texture, the lantern glass
		/// and bulbs in one warm emissive material, and a thin capsule round each post (the wreath and lantern are out of reach).
		/// Lamps are optional: a failure leaves the rest of the dressing in place.
		/// </summary>
		private static void PlaceLamps(VillageAssets kit, List<Placement> lamps, Shader shader)
		{
			if (lamps.Count == 0)
			{
				return;
			}
			GameObject group = null;
			try
			{
				var (body, bulbs) = StreetLampMesh.Build();
				var vertices = new List<Vector3>();
				var normals = new List<Vector3>();
				var uv = new List<Vector2>();
				var bodyFaces = new List<int>();
				var bulbFaces = new List<int>();
				group = new GameObject("Street lamps");
				group.transform.SetParent(kit.transform, false);
				foreach (Placement lamp in lamps)
				{
					var position = new Vector3(lamp.X, 0f, lamp.Z);
					Quaternion rotation = Quaternion.Euler(0f, lamp.Yaw, 0f);
					Append(body, bodyFaces);
					Append(bulbs, bulbFaces);

					var post = new GameObject("Street lamp post");
					post.transform.SetParent(group.transform, false);
					post.transform.localPosition = position;
					CapsuleCollider pole = post.AddComponent<CapsuleCollider>();
					pole.radius = StreetLampMesh.PoleRadius;
					pole.height = StreetLampMesh.PostHeight;
					pole.center = Vector3.up * (pole.height * 0.5f);

					void Append(StreetLampMesh.Builder part, List<int> faces)
					{
						int first = vertices.Count;
						foreach (int index in part.T)
						{
							faces.Add(first + index);
						}
						for (int i = 0; i < part.V.Count; i++)
						{
							vertices.Add(position + rotation * part.V[i]);
							normals.Add(rotation * part.N[i]);
						}
						uv.AddRange(part.Uv);
					}
				}

				Mesh mesh = new Mesh { name = "Street lamps", indexFormat = IndexFormat.UInt32 };
				mesh.SetVertices(vertices);
				mesh.SetNormals(normals);
				mesh.SetUVs(0, uv);
				mesh.subMeshCount = 2;
				mesh.SetTriangles(bodyFaces, 0);
				mesh.SetTriangles(bulbFaces, 1);
				mesh.RecalculateBounds();
				kit.Own(mesh);

				var palette = new Texture2D(StreetLampMesh.Palette.Length, 1, TextureFormat.RGBA32, false)
				{
					filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp, hideFlags = HideFlags.HideAndDontSave,
				};
				palette.SetPixels32(StreetLampMesh.Palette);
				palette.Apply(false, true);
				kit.Own(palette);
				Material trim = new Material(shader) { color = Color.white, hideFlags = HideFlags.HideAndDontSave };
				trim.SetFloat("_Smoothness", 0f);
				if (trim.HasProperty("_BaseMap"))
				{
					trim.SetTexture("_BaseMap", palette);
				}
				if (trim.HasProperty("_MainTex"))
				{
					trim.SetTexture("_MainTex", palette);
				}
				kit.Own(trim);
				Color glow = StreetLampMesh.Bulb;
				Material bulb = new Material(shader) { color = glow, hideFlags = HideFlags.HideAndDontSave };
				bulb.SetFloat("_Smoothness", 0f);
				bulb.EnableKeyword("_EMISSION");
				bulb.SetColor("_EmissionColor", glow * 3f);
				kit.Own(bulb);

				group.AddComponent<MeshFilter>().sharedMesh = mesh;
				MeshRenderer renderer = group.AddComponent<MeshRenderer>();
				renderer.sharedMaterials = new[] { trim, bulb };
				renderer.shadowCastingMode = ShadowCastingMode.Off;
			}
			catch (Exception e)
			{
				if (group != null)
				{
					group.SetActive(false);
					Object.Destroy(group);
				}
				Mod.Log.LogWarning("Could not put up the Workshop street lamps: " + e);
			}
		}

		private static Transform Add(VillageAssets kit, Placement piece)
		{
			Vector3 position = new Vector3(piece.X, 0f, piece.Z);
			Quaternion rotation = Quaternion.Euler(0f, piece.Yaw, 0f);
			return piece.Piece switch
			{
				Scenery.IceShelf => kit.Add(ArcticAsset.IceShelf, position, rotation),
				Scenery.IceSpires => kit.Add(ArcticAsset.IceSpires, position, rotation),
				Scenery.Snowbank => kit.Add(ArcticAsset.Snowbank, position, rotation),
				Scenery.RailSection => kit.Add(ArcticAsset.RailSection, position, rotation),
				Scenery.NorthPolePlatform => kit.Add(ArcticAsset.NorthPolePlatform, position, rotation),
				// The factory front gets a mesh collider (AddCollider), which needs the mesh's shape kept readable.
				_ => kit.Add((VillageAsset)Enum.Parse(typeof(VillageAsset), piece.Piece.ToString()), position, rotation,
					keepReadable: piece.Piece == Scenery.SantasWorkshop),
			};
		}

		/// <summary>A box round each piece; the factory front keeps its real shape so the road runs through its opening.</summary>
		private static void AddCollider(Transform prop, Scenery piece)
		{
			Mesh mesh = prop.GetComponent<MeshFilter>().sharedMesh;
			if (piece == Scenery.SantasWorkshop)
			{
				prop.gameObject.AddComponent<MeshCollider>().sharedMesh = mesh;
				return;
			}
			BoxCollider box = prop.gameObject.AddComponent<BoxCollider>();
			box.center = mesh.bounds.center;
			box.size = mesh.bounds.size;
		}
	}
}

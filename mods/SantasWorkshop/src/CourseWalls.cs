using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace HalfGripSantasWorkshop
{
	/// <summary>Places the Village Streets and Frozen Lake storefront meshes and their continuous collision faces.</summary>
	internal static class CourseWalls
	{
		internal static void Place(Transform course, Shader shader, List<Object> assets)
		{
			var glide = new PhysicsMaterial("Workshop storefronts")
			{
				staticFriction = 0f, dynamicFriction = 0f, frictionCombine = PhysicsMaterialCombine.Minimum,
				bounciness = 0f, bounceCombine = PhysicsMaterialCombine.Minimum,
			};
			assets.Add(glide);
			var materials = new Material[VillageFacade.Palette.Length];
			for (int i = 0; i < materials.Length; i++)
			{
				Color color = VillageFacade.Palette[i];
				var material = new Material(shader) { color = color, hideFlags = HideFlags.HideAndDontSave };
				// Keep the painted sets legible at night with material emission, without adding a light for each shop.
				material.EnableKeyword("_EMISSION");
				material.SetColor("_EmissionColor", color * (i is VillageFacade.WindowLight or VillageFacade.HolidayLight ? 0.68f : 0.07f));
				assets.Add(material);
				materials[i] = material;
			}
			foreach (bool lake in new[] { false, true })
			{
				string name = lake ? "Frozen Lake village frontage" : "Village Streets frontage";
				var root = new GameObject(name);
				root.transform.SetParent(course, false);
				var (chunks, collision, _, _, _) = VillageFacade.Build(lake);
				foreach (TestRoute.Surface[] chunk in chunks)
				{
					var block = new GameObject("Storefront row");
					block.transform.SetParent(root.transform, false);
					Mesh appearance = MeshFor(name, chunk);
					assets.Add(appearance);
					block.AddComponent<MeshFilter>().sharedMesh = appearance;
					var renderer = block.AddComponent<MeshRenderer>();
					renderer.sharedMaterials = materials;
					renderer.shadowCastingMode = ShadowCastingMode.Off;
				}
				Mesh shell = MeshFor(name + " collision", new[] { collision });
				assets.Add(shell);
				var collider = root.AddComponent<MeshCollider>();
				collider.sharedMaterial = glide;
				collider.sharedMesh = shell;
				if (lake) PlaceIce(root.transform, shader, assets);
			}
		}

		private static void PlaceIce(Transform root, Shader shader, List<Object> assets)
		{
			var surface = new GameObject("Frozen lake surface");
			surface.transform.SetParent(root, false);
			Mesh mesh = MeshFor(surface.name, LakeScenery.Build());
			assets.Add(mesh);
			surface.AddComponent<MeshFilter>().sharedMesh = mesh;
			var materials = new Material[LakeScenery.Palette.Length];
			for (int i = 0; i < materials.Length; i++)
			{
				Color color = LakeScenery.Palette[i];
				var material = new Material(shader) { color = color, hideFlags = HideFlags.HideAndDontSave };
				material.SetFloat("_Smoothness", 0.56f);
				material.EnableKeyword("_EMISSION");
				material.SetColor("_EmissionColor", color * 0.17f);
				assets.Add(material);
				materials[i] = material;
			}
			var renderer = surface.AddComponent<MeshRenderer>();
			renderer.sharedMaterials = materials;
			renderer.shadowCastingMode = ShadowCastingMode.Off;
		}

		private static Mesh MeshFor(string name, TestRoute.Surface[] surfaces)
		{
			var vertices = new List<Vector3>();
			var indices = new List<int>[surfaces.Length];
			for (int i = 0; i < surfaces.Length; i++)
			{
				TestRoute.Surface surface = surfaces[i];
				int offset = vertices.Count;
				vertices.AddRange(surface.Vertices);
				indices[i] = new List<int>(surface.Triangles.Count);
				foreach (int index in surface.Triangles)
				{
					indices[i].Add(offset + index);
				}
			}
			var mesh = new Mesh { name = name, indexFormat = IndexFormat.UInt32, subMeshCount = surfaces.Length };
			mesh.SetVertices(vertices);
			for (int i = 0; i < indices.Length; i++)
			{
				mesh.SetTriangles(indices[i], i, false);
			}
			mesh.RecalculateNormals();
			mesh.RecalculateBounds();
			return mesh;
		}
	}
}

using System;
using System.Collections.Generic;
using UnityEngine;
using Object = UnityEngine.Object;

namespace HalfGripSantasWorkshop
{
	/// <summary>Owns and shares meshes and materials for scenery added by the route dresser.</summary>
	internal sealed class VillageAssets : MonoBehaviour
	{
		private const float UnitsPerMetre = 3.3f;
		private readonly List<Object> resources = new List<Object>();
		private readonly Dictionary<string, (Mesh mesh, Material[] materials)> models =
			new Dictionary<string, (Mesh, Material[])>(StringComparer.Ordinal);
		private Material[] palette;

		internal static VillageAssets Create(Transform parent, Shader shader)
		{
			if (shader == null)
			{
				throw new ArgumentNullException(nameof(shader));
			}
			GameObject root = new GameObject("Village scenery");
			root.transform.SetParent(parent, false);
			VillageAssets assets = root.AddComponent<VillageAssets>();
			try
			{
				assets.BuildPalette(shader);
				return assets;
			}
			catch
			{
				Object.Destroy(root);
				throw;
			}
		}

		/// <summary>
		/// A Village piece. <paramref name="keepReadable"/> keeps the mesh's own copy of its shape for a mesh collider: Unity cannot
		/// build collision from a mesh made in code once that copy is dropped (<see cref="PackedMesh.ReadMesh"/>).
		/// </summary>
		internal Transform Add(VillageAsset asset, Vector3 localPosition, Quaternion localRotation, bool keepReadable = false) =>
			AddModel(asset.ToString(), VillageModels.Data(asset), localPosition, localRotation, keepReadable);

		internal Transform Add(ArcticAsset asset, Vector3 localPosition, Quaternion localRotation) =>
			AddModel(asset.ToString(), ArcticModels.Data(asset), localPosition, localRotation);

		private Transform AddModel(string name, string data, Vector3 localPosition, Quaternion localRotation, bool keepReadable = false)
		{
			// A shared mesh is read once: the first piece of a kind decides. Only the factory front asks to keep its shape.
			if (!models.TryGetValue(name, out var model) || (keepReadable && !model.mesh.isReadable))
			{
				model = PackedMesh.ReadMesh(name, data, palette, UnitsPerMetre, resources, keepReadable: keepReadable);
				models[name] = model;
			}
			return Attach(name, model, localPosition, localRotation);
		}

		/// <summary>Destroys a mesh, texture or material built elsewhere along with the kit.</summary>
		internal void Own(Object resource) => resources.Add(resource);

		internal void AddPacked(string name, string data)
		{
			var model = PackedMesh.ReadMesh(name, data, palette, UnitsPerMetre, resources);
			Attach(name, model, Vector3.zero, Quaternion.identity);
		}

		private Transform Attach(string name, (Mesh mesh, Material[] materials) model,
			Vector3 localPosition, Quaternion localRotation)
		{
			GameObject prop = new GameObject(name);
			prop.transform.SetParent(transform, false);
			prop.transform.SetLocalPositionAndRotation(localPosition, localRotation);
			prop.AddComponent<MeshFilter>().sharedMesh = model.mesh;
			prop.AddComponent<MeshRenderer>().sharedMaterials = model.materials;
			return prop.transform;
		}

		private void BuildPalette(Shader shader)
		{
			palette = new Material[VillageModels.Colors.Length];
			for (int i = 0; i < palette.Length; i++)
			{
				uint rgb = VillageModels.Colors[i];
				Color color = new Color32((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb, 255);
				Material paint = new Material(shader) { color = color, hideFlags = HideFlags.HideAndDontSave };
				resources.Add(paint);
				paint.SetFloat("_Smoothness", VillageModels.Smoothness[i]);
				paint.EnableKeyword("_EMISSION");
				paint.SetColor("_EmissionColor", color * VillageModels.Emission[i]);
				palette[i] = paint;
			}
		}

		private void OnDestroy()
		{
			foreach (Object resource in resources)
			{
				Object.Destroy(resource);
			}
		}
	}
}

using System;
using UnityEngine;

namespace HalfGripOpenWorld
{
	/// <summary>
	/// The tractor trailer's meshes in Unity's frame and game units, from <see cref="TruckModel"/> (x mirrored, so the triangles' winding
	/// is reversed), and its materials: a pixel-art atlas for each livery (<see cref="Liveries"/>), point filtered like the world's own
	/// textures. Every livery paints the same skins at the same places, so the one mesh wears any of them. The meshes are made once and kept
	/// (they are the same every race); the materials are the race's (freed with the world).
	/// </summary>
	internal static class TruckMesh
	{
		/// <summary>Game units per metre.</summary>
		internal const float Scale = 3.3f;

		private static Mesh tractor, trailer, wheel;

		/// <summary>
		/// The liveries' atlases in <c>textures\</c>, in <c>tools/truck/truck.py</c>'s order (<c>LIVERIES</c>): WARP Trucking, Shoopz, Flowers
		/// By Irene, New Dominion Freight Line.
		/// </summary>
		internal static readonly string[] Liveries = { "truck.png", "truck_shoopz.png", "truck_fbi.png", "truck_ndfl.png" };

		/// <summary>
		/// The livery truck <paramref name="car"/> wears: from its car's number alone (an integer hash), so it is the same every race and on every
		/// machine in a room, and the same drawn, as a physics truck and as a stand-in.
		/// </summary>
		internal static int LiveryOf(int car)
		{
			uint h = unchecked((uint)car * 2654435761u);
			h ^= h >> 15;
			h = unchecked(h * 2246822519u);
			h ^= h >> 13;
			return (int)(h % (uint)Liveries.Length);
		}

		internal static Mesh Tractor => tractor ??= Make("OpenWorld Tractor", TruckModel.TractorPos, TruckModel.TractorNrm, TruckModel.TractorUv, TruckModel.TractorIdx);

		internal static Mesh Trailer => trailer ??= Make("OpenWorld Trailer", TruckModel.TrailerPos, TruckModel.TrailerNrm, TruckModel.TrailerUv, TruckModel.TrailerIdx);

		internal static Mesh Wheel => wheel ??= Make("OpenWorld Truck Wheel", TruckModel.WheelPos, TruckModel.WheelNrm, TruckModel.WheelUv, TruckModel.WheelIdx);

		/// <summary>The kingpin in the tractor's frame (Unity's, units): where the trailer's origin goes coupled.</summary>
		internal static Vector3 Kingpin => new Vector3(-TruckModel.Kingpin[0], 0f, TruckModel.Kingpin[2]) * Scale;

		/// <summary>Wheel <paramref name="i"/>'s middle in its vehicle's frame (Unity's, units), and whether it steers.</summary>
		internal static Vector3 WheelAt(float[] list, int i, out bool steers)
		{
			steers = list[i * 3 + 2] > 0.5f;
			return new Vector3(-list[i * 3], TruckModel.TyreRadius, list[i * 3 + 1]) * Scale;
		}

		private static Mesh Make(string name, float[] pos, float[] nrm, float[] uv, int[] idx)
		{
			int n = pos.Length / 3;
			Vector3[] v = new Vector3[n];
			Vector3[] nn = new Vector3[n];
			Vector2[] t = new Vector2[n];
			for (int i = 0; i < n; i++)
			{
				v[i] = new Vector3(-pos[i * 3], pos[i * 3 + 1], pos[i * 3 + 2]) * Scale;
				nn[i] = new Vector3(-nrm[i * 3], nrm[i * 3 + 1], nrm[i * 3 + 2]);
				t[i] = new Vector2(uv[i * 2], uv[i * 2 + 1]);
			}
			// Mirrored, a counter-clockwise triangle is clockwise seen from outside, which is Unity's front.
			int[] tri = new int[idx.Length];
			for (int i = 0; i < idx.Length; i += 3)
			{
				tri[i] = idx[i];
				tri[i + 1] = idx[i + 2];
				tri[i + 2] = idx[i + 1];
			}
			// Every face has its own vertices and normals from the model: never RecalculateNormals (the wheels are smooth round).
			Mesh m = new Mesh { name = name, hideFlags = HideFlags.HideAndDontSave };
			m.vertices = v;
			m.normals = nn;
			m.uv = t;
			m.triangles = tri;
			m.RecalculateBounds();
			m.UploadMeshData(false);
			return m;
		}

		/// <summary>
		/// Livery <paramref name="livery"/>'s material on the race's lit shader: its atlas, or plain grey with a warning if it is missing. The
		/// caller frees it with the world (<see cref="WorldAssets"/>), and its texture with it.
		/// </summary>
		internal static Material Material(Shader lit, int livery = 0)
		{
			livery = livery >= 0 && livery < Liveries.Length ? livery : 0;
			Texture2D tex = Load(Liveries[livery]);
			Material m = new Material(lit) { name = "OpenWorld Truck " + livery, hideFlags = HideFlags.HideAndDontSave };
			if (tex != null)
			{
				if (m.HasProperty("_BaseMap"))
				{
					m.SetTexture("_BaseMap", tex);
				}
				if (m.HasProperty("_MainTex"))
				{
					m.SetTexture("_MainTex", tex);
				}
			}
			Color c = tex != null ? Color.white : new Color(0.6f, 0.6f, 0.6f);
			if (m.HasProperty("_BaseColor"))
			{
				m.SetColor("_BaseColor", c);
			}
			if (m.HasProperty("_Color"))
			{
				m.SetColor("_Color", c);
			}
			if (m.HasProperty("_Smoothness"))
			{
				m.SetFloat("_Smoothness", 0.3f);
			}
			if (m.HasProperty("_Metallic"))
			{
				m.SetFloat("_Metallic", 0f);
			}
			return m;
		}

		private static Texture2D Load(string file)
		{
			try
			{
				string path = System.IO.Path.Combine(Mod.Ctx.Folder, "textures", file);
				if (!System.IO.File.Exists(path))
				{
					Mod.Log.LogWarning("The truck's texture " + path + " is missing: trucks in that livery are drawn plain grey");
					return null;
				}
				Texture2D tex = new Texture2D(2, 2, TextureFormat.RGBA32, true) { name = "OpenWorld " + file, hideFlags = HideFlags.HideAndDontSave };
				if (!ImageConversion.LoadImage(tex, System.IO.File.ReadAllBytes(path), false))
				{
					UnityEngine.Object.Destroy(tex);
					Mod.Log.LogWarning("The truck's texture " + path + " could not be read: trucks in that livery are drawn plain grey");
					return null;
				}
				// Pixel art: point filtered like the roads' and buildings' textures; the atlas pads each skin so mipmaps keep to it.
				tex.filterMode = FilterMode.Point;
				tex.wrapMode = TextureWrapMode.Clamp;
				tex.Apply(true, true);
				return tex;
			}
			catch (Exception e)
			{
				Mod.Log.LogWarning("The truck's texture could not be loaded (trucks in that livery are drawn plain grey): " + e.Message);
				return null;
			}
		}
	}
}

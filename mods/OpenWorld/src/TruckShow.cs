using System;
using UnityEngine;

namespace HalfGripOpenWorld
{
	/// <summary>
	/// A look at the tractor trailer before it drives (the owner: "just to start off, model the truck and trailer"): with ShowCoords on,
	/// the Show truck key (Settings > Controls, Insert unless rebound) parks one broadside 35 units ahead of the car, on the ground, a
	/// wall to drive into; again moves it and puts it in the next livery (<see cref="TruckMesh.Liveries"/>). Drawn from <see cref="TruckMesh"/>,
	/// the front wheels steered a little so they read.
	/// </summary>
	internal sealed class TruckShow : MonoBehaviour
	{
		private TrackManager tm;
		private Shader lit;
		private WorldAssets assets;
		private Material material;
		private readonly Material[] liveries = new Material[TruckMesh.Liveries.Length];
		private int shown = -1;
		private GameObject truck;
		private int groundMask;

		internal void Setup(TrackManager track, Shader shader, WorldAssets made)
		{
			tm = track;
			lit = shader;
			assets = made;
			int floor = LayerMask.NameToLayer("Floor");
			groundMask = (1 << 0) | (floor >= 0 ? 1 << floor : 0);
		}

		private void Update()
		{
			if (Mod.ShowTruckKey == null || !Mod.ShowCoords.Value || !Mod.ShowTruckKey.Down)
			{
				return;
			}
			try
			{
				Show();
			}
			catch (Exception e)
			{
				Mod.Log.LogWarning("The truck could not be shown: " + e.Message);
			}
		}

		private void Show()
		{
			Transform car = tm != null && tm.playerCarController != null ? tm.playerCarController.transform : null;
			if (car == null)
			{
				return;
			}
			shown = (shown + 1) % liveries.Length;
			if (liveries[shown] == null)
			{
				liveries[shown] = TruckMesh.Material(lit, shown);
				assets?.Add(liveries[shown]);
			}
			material = liveries[shown];
			if (truck == null)
			{
				truck = Build();
			}
			foreach (MeshRenderer r in truck.GetComponentsInChildren<MeshRenderer>(true))
			{
				r.sharedMaterial = material;
			}
			// Out of the way of its own ground rays while it moves.
			truck.SetActive(false);
			Vector3 fwd = Vector3.ProjectOnPlane(car.forward, Vector3.up);
			fwd = fwd.sqrMagnitude > 1e-4f ? fwd.normalized : Vector3.forward;
			Vector3 side = Vector3.Cross(Vector3.up, fwd);
			// Broadside, its middle ahead of the car: the tractor's origin is about a third of the way back from its nose.
			Vector3 at = car.position + fwd * 35f - side * 25f;
			float y = car.position.y;
			if (Physics.Raycast(new Vector3(at.x, car.position.y + 60f, at.z), Vector3.down, out RaycastHit hit, 160f, groundMask, QueryTriggerInteraction.Ignore))
			{
				y = hit.point.y;
			}
			truck.transform.SetPositionAndRotation(new Vector3(at.x, y, at.z), Quaternion.LookRotation(side, Vector3.up));
			truck.SetActive(true);
			Mod.Info("Truck shown in " + TruckMesh.Liveries[shown] + " at scene " + truck.transform.position.ToString("0.0") + ", world " + (truck.transform.position.x + Origin.X).ToString("0") + ", " + (truck.transform.position.z + Origin.Z).ToString("0"));
		}

		private GameObject Build()
		{
			// A scene root, so the floating origin moves it.
			GameObject root = new GameObject("OpenWorld Truck (show)");
			Part(root.transform, "Tractor", TruckMesh.Tractor, Vector3.zero, Quaternion.identity);
			Wheels(root.transform, TruckModel.TractorWheels, 12f);
			GameObject trailer = new GameObject("Trailer");
			trailer.transform.SetParent(root.transform, false);
			trailer.transform.localPosition = TruckMesh.Kingpin;
			Part(trailer.transform, "Van", TruckMesh.Trailer, Vector3.zero, Quaternion.identity);
			Wheels(trailer.transform, TruckModel.TrailerWheels, 0f);
			// Walls to drive into: the tractor and the van, each a box over its length.
			float s = TruckMesh.Scale;
			Collide(root, new Vector3(0f, 2.15f, (TruckModel.TractorEnds[0] + TruckModel.TractorEnds[1]) / 2f) * s,
				new Vector3(2.5f, 3.5f, TruckModel.TractorEnds[1] - TruckModel.TractorEnds[0]) * s);
			Collide(trailer, new Vector3(0f, 2.3f, (TruckModel.TrailerEnds[0] + TruckModel.TrailerEnds[1]) / 2f) * s,
				new Vector3(2f * TruckModel.HalfWidth, 3.6f, TruckModel.TrailerEnds[1] - TruckModel.TrailerEnds[0]) * s);
			return root;
		}

		private void Wheels(Transform parent, float[] list, float steer)
		{
			for (int i = 0; i < list.Length / 3; i++)
			{
				Vector3 at = TruckMesh.WheelAt(list, i, out bool steers);
				Part(parent, "Wheel" + i, TruckMesh.Wheel, at, Quaternion.Euler(0f, steers ? steer : 0f, 0f));
			}
		}

		private void Part(Transform parent, string name, Mesh mesh, Vector3 at, Quaternion turn)
		{
			GameObject go = new GameObject(name);
			go.transform.SetParent(parent, false);
			go.transform.localPosition = at;
			go.transform.localRotation = turn;
			go.AddComponent<MeshFilter>().sharedMesh = mesh;
			MeshRenderer r = go.AddComponent<MeshRenderer>();
			r.sharedMaterial = material;
		}

		private static void Collide(GameObject go, Vector3 centre, Vector3 size)
		{
			BoxCollider b = go.AddComponent<BoxCollider>();
			b.center = centre;
			b.size = size;
		}

		private void OnDestroy()
		{
			if (truck != null)
			{
				Destroy(truck);
			}
		}
	}
}

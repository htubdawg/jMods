using System;
using System.Collections.Generic;
using UnityEngine;
using Object = UnityEngine.Object;

namespace HalfGripSantasWorkshop
{
	/// <summary>Assembles the train in rail-relative space. The finale supplies each car's route pose.</summary>
	internal sealed class BerkshireConsist
	{
		private const float UnitsPerMetre = 3.3f;
		private readonly List<(Transform Wheel, float Radius)> wheels = new List<(Transform, float)>();
		private readonly Transform rods;
		private readonly Vector3 rodRest;
		private Transform driver;
		private readonly Transform[] cars;

		internal IReadOnlyList<Transform> Cars => cars;
		internal Transform SteamOutlet { get; }

		internal static BerkshireConsist Create(Transform parent, Shader shader, int coaches)
		{
			if (coaches < 2 || coaches > 4)
			{
				throw new ArgumentOutOfRangeException(nameof(coaches));
			}
			VillageAssets assets = VillageAssets.Create(parent, shader);
			assets.gameObject.name = "North Pole train";
			try
			{
				return new BerkshireConsist(assets, coaches);
			}
			catch
			{
				Object.Destroy(assets.gameObject);
				throw;
			}
		}

		private BerkshireConsist(VillageAssets assets, int coaches)
		{
			cars = new Transform[coaches + 2];
			cars[0] = AddCar(assets, ArcticAsset.Locomotive, ArcticModels.EngineAxles, 0);
			cars[1] = AddCar(assets, ArcticAsset.Tender, ArcticModels.TenderAxles, ArcticModels.TenderOffset);
			for (int i = 0; i < coaches; i++)
			{
				cars[i + 2] = AddCar(assets, ArcticAsset.Coach, ArcticModels.CoachAxles,
					ArcticModels.FirstCoachOffset - i * ArcticModels.CoachPitch);
			}

			rodRest = new Vector3(0f, ArcticModels.RodHeight, ArcticModels.RodZ) * UnitsPerMetre;
			rods = assets.Add(ArcticAsset.SideRods, rodRest, Quaternion.identity);
			rods.SetParent(cars[0], false);

			SteamOutlet = Anchor("Stack outlet", new Vector3(0f, 4.44f, 4.16f), cars[0]);
			Light lamp = Anchor("Headlamp", new Vector3(0f, 3.24f, 5.37f), cars[0]).gameObject.AddComponent<Light>();
			lamp.type = LightType.Spot;
			lamp.color = new Color(1f, .82f, .57f);
			lamp.range = 65f * UnitsPerMetre;
			lamp.spotAngle = 30f;
			lamp.intensity = 3f;
		}

		private Transform AddCar(VillageAssets assets, ArcticAsset body,
			(ArcticAsset Asset, float Radius, float Z)[] axles, float z)
		{
			Transform car = assets.Add(body, new Vector3(0, 0, z * UnitsPerMetre), Quaternion.identity);
			foreach (var (asset, radius, axleZ) in axles)
			{
				Vector3 hub = new Vector3(0f, radius, axleZ) * UnitsPerMetre;
				Transform wheel = assets.Add(asset, hub, Quaternion.identity);
				wheel.SetParent(car, false);
				wheels.Add((wheel, radius * UnitsPerMetre));
				if (asset == ArcticAsset.DriveAxle)
				{
					driver = wheel;
				}
			}
			return car;
		}

		private static Transform Anchor(string name, Vector3 metres, Transform parent)
		{
			Transform anchor = new GameObject(name).transform;
			anchor.SetParent(parent, false);
			anchor.localPosition = metres * UnitsPerMetre;
			return anchor;
		}

		internal void TurnWheels(float distance)
		{
			foreach (var (wheel, radius) in wheels)
			{
				wheel.localRotation = Quaternion.AngleAxis(distance / radius * Mathf.Rad2Deg, Vector3.right);
			}
			// The four driver pins share a phase, so each coupling rod translates as a whole.
			Vector3 pin = Vector3.up * (ArcticModels.PinRadius * UnitsPerMetre);
			rods.localPosition = rodRest + driver.localRotation * pin - pin;
		}
	}
}

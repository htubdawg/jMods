using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace HalfGripSantasWorkshop
{
	/// <summary>Owns the sleigh and its five-buck team. The caller sets the root pose and flight time.</summary>
	internal sealed class SleighRig : MonoBehaviour
	{
		// Formation from HalfGripOpenWorld@e3abf22fee80d1deac9aeefc391f863dfa99f1fa:tools/santa/README.md.
		private static readonly (float X, float Y, float Z, float Phase, float Size)[] Formation =
		{
			(-.80f, .02f, 3.25f, .32f, 1.06f), (.80f, .03f, 3.34f, 2.71f, 1.06f),
			(-.81f, .14f, 5.80f, 4.58f, 1.06f), (.81f, .19f, 5.90f, 1.33f, 1.06f),
			(0f, .35f, 8.51f, 3.82f, 1.12f),
		};

		private readonly List<Object> owned = new List<Object>();
		private readonly Transform[][] bones = new Transform[Formation.Length][];
		private ReindeerTeam bucks;
		private SleighHarness harness;
		private Vector3[] hooks;
		private readonly ParticleSystem[] runners = new ParticleSystem[2];
		internal Transform Nose { get; private set; }
		internal AudioClip Bells { get; private set; }

		internal static SleighRig Create(Transform parent, string modFolder, Shader shader)
		{
			var root = new GameObject("Santa's sleigh team");
			root.transform.SetParent(parent, false);
			SleighRig rig = root.AddComponent<SleighRig>();
			try
			{
				rig.Build(modFolder, shader);
				return rig;
			}
			catch
			{
				root.SetActive(false);
				Object.Destroy(root);
				throw;
			}
		}

		private void Build(string modFolder, Shader shader)
		{
			gameObject.AddComponent<MeshFilter>().sharedMesh =
				SleighAssets.Model(modFolder, shader, owned, out var paints, out hooks);
			gameObject.AddComponent<MeshRenderer>().sharedMaterials = paints;
			Bells = SleighAssets.Bells(modFolder, owned);
			bucks = new ReindeerTeam(shader);
			for (int i = 0; i < Formation.Length; i++)
			{
				var (x, y, z, _, size) = Formation[i];
				bones[i] = bucks.AddBuck(transform, new Vector3(-x, y, z) * 3.3f, size);
			}
			Nose = new GameObject("Lead buck nose").transform;
			Nose.SetParent(bones[4][5], false);
			Nose.localPosition = new Vector3(0f, -.031f, .265f) * 3.3f;
			GameObject core = GameObject.CreatePrimitive(PrimitiveType.Sphere);
			core.name = "Red nose core";
			core.transform.SetParent(Nose, false);
			core.transform.localScale = new Vector3(.045f, .034f, .032f) * 6.6f;
			Collider collider = core.GetComponent<Collider>();
			collider.enabled = false;
			Object.Destroy(collider);
			var renderer = core.GetComponent<MeshRenderer>();
			renderer.shadowCastingMode = ShadowCastingMode.Off;
			renderer.sharedMaterial = SleighAssets.Lit(shader, owned, core.name, new Color(.85f, .024f, .014f), .24f);
			SleighAssets.Emit(renderer.sharedMaterial, new Color(3.8f, .065f, .015f));
			harness = new SleighHarness(transform, bones, shader, owned);
			BuildRunnerTrail(modFolder);
			Pose(0f);
		}

		// World-space trails and runner positions from OpenWorld/src/SantaFlyover.cs at e3abf22fee80d1deac9aeefc391f863dfa99f1fa.
		private void BuildRunnerTrail(string modFolder)
		{
			Material material = SleighAssets.Sparkle(modFolder, owned);
			if (material == null)
			{
				Mod.Log.LogWarning("Santa's runner sparkle shader is unavailable.");
				return;
			}
			for (int i = 0; i < runners.Length; i++)
			{
				GameObject emitter = new GameObject("Runner sparkles");
				emitter.transform.SetParent(transform, false);
				emitter.transform.localPosition = new Vector3(i == 0 ? -0.76f : 0.76f, 0.18f, -1.63f) * 3.3f;
				ParticleSystem particles = emitter.AddComponent<ParticleSystem>();
				var main = particles.main;
				main.playOnAwake = false;
				main.simulationSpace = ParticleSystemSimulationSpace.World;
				main.startColor = new Color(1f, 0.88f, 0.62f, 0.95f);
				main.startSpeed = 0f;
				main.startSize = new ParticleSystem.MinMaxCurve(0.58f, 1.12f);
				main.startLifetime = new ParticleSystem.MinMaxCurve(0.8f, 1.5f);
				main.gravityModifier = 0.08f;
				main.maxParticles = 96;
				var emission = particles.emission;
				emission.rateOverTime = 0f;
				emission.rateOverDistance = 0.48f;
				var shape = particles.shape;
				shape.enabled = false;
				var fade = particles.colorOverLifetime;
				fade.enabled = true;
				var gradient = new Gradient();
				gradient.SetKeys(new[] { new GradientColorKey(Color.white, 0f), new GradientColorKey(Color.white, 1f) },
					new[] { new GradientAlphaKey(1f, 0f), new GradientAlphaKey(0f, 1f) });
				fade.color = gradient;
				var renderer = emitter.GetComponent<ParticleSystemRenderer>();
				renderer.sharedMaterial = material;
				renderer.renderMode = ParticleSystemRenderMode.Billboard;
				renderer.alignment = ParticleSystemRenderSpace.View;
				renderer.shadowCastingMode = ShadowCastingMode.Off;
				renderer.receiveShadows = false;
				runners[i] = particles;
			}
		}

		internal void Pose(float flightTime)
		{
			for (int i = 0; i < Formation.Length; i++)
			{
				bucks.Gallop(bones[i], flightTime, Formation[i].Phase);
			}
			harness.Draw(transform, hooks, bones, flightTime);
			if (flightTime > 0f)
			{
				foreach (ParticleSystem runner in runners)
				{
					if (runner != null && !runner.isPlaying)
					{
						runner.Play();
					}
				}
			}
		}

		private void OnDestroy()
		{
			bucks?.Dispose();
			foreach (Object resource in owned)
			{
				Object.Destroy(resource);
			}
		}
	}
}

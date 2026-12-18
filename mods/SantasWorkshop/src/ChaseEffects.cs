using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace HalfGripSantasWorkshop
{
	/// <summary>Owns the temporary blast, snow and slick effects for this race scene.</summary>
	internal sealed class ChaseEffects : MonoBehaviour
	{
		private const float WaveDuration = 0.32f;
		private const float FlashDuration = 0.18f;
		private static readonly float[] SnowRadii = { 14f, 23f, 34f, 47f, 63f, 84f, 110f, 142f };
		private const byte SnowLayerAlpha = 88;
		private const float WhiteoutFogStart = 3f;
		private Transform coverOrb;
		private ParticleSystem coverSnow;
		private bool coverSnowPlayed;

		private const float FrostFogEnd = 40f, SnowFogEnd = 53f;
		private const float SnowSpin = 52f;
		private static readonly Color WaveColor = new Color(0.76f, 0.94f, 1f);
		private readonly List<Object> assets = new List<Object>();
		private ParticleSystem flame, sparks, smoke, frost, breath;
		private readonly ParticleSystem[] nitro = new ParticleSystem[2];
		private Mesh chip;
		private Transform slick, snowStorm;
		private readonly Transform[] snowShells = new Transform[SnowRadii.Length];
		private Material ice, allyTracer;
		private TrackManager manager;
		private GameObject stockBlast;
		private AudioClip stockBoom;
		private sealed class BlastWave
		{
			internal Transform Shape;
			internal Material Paint;
			internal Light Flash;
			internal float Age, Radius;
		}

		private sealed class BarrelSpill
		{
			internal Transform Shape;
			internal Vector3 Center, Forward, Right;
			internal float Distance, Left;
		}

		private readonly BlastWave[] waves = { new BlastWave(), new BlastWave() };
		private readonly BarrelSpill[] spills = { new BarrelSpill(), new BarrelSpill() };
		private Vector3 slickCenter, slickForward;
		private float slickLeft, snowLeft, frostLeft;
		private float frontIce;
		private bool fogApplied, previousFog;
		private FogMode previousFogMode;
		private Color previousFogColor;
		private float previousFogStart, previousFogEnd;
		internal TruckFinaleScene Finale { private get; set; }
		internal bool IceCloudActive => snowLeft > 0f || frostLeft > 0f;

		internal float Grip(Vector3 position, bool localDriver)
		{
			if (OnIceSpill(spills[0], position) || OnIceSpill(spills[1], position))
			{
				return IceSpill.Grip;
			}
			if (Finale != null && Finale.OnIce(position))
			{
				return TruckFinaleRules.IceGrip;
			}
			if (OnSlick(position))
			{
				return 0.20f;
			}
			return localDriver ? Mathf.Lerp(1f, 0.55f, frostLeft > 0f ? 1f : frontIce) : 1f;
		}

		private static bool OnIceSpill(BarrelSpill spill, Vector3 position)
		{
			Vector3 offset = position - spill.Center;
			return spill.Left > 0f && Mathf.Abs(offset.y) < 3f &&
				IceSpill.Contains(Vector3.Dot(offset, spill.Right), Vector3.Dot(offset, spill.Forward));
		}

		internal bool IceInLane(ChasePath path, float start, float end, float lane)
		{
			foreach (BarrelSpill spill in spills)
			{
				if (spill.Left <= 0f) continue;
				float from = Mathf.Max(start, spill.Distance - 18f), to = Mathf.Min(end, spill.Distance + 18f);
				for (float distance = from; distance <= to; distance += 3f)
				{
					if (OnIceSpill(spill, path.Sample(distance, lane).Point)) return true;
				}
				if (from <= to && OnIceSpill(spill, path.Sample(to, lane).Point)) return true;
			}
			return false;
		}

		private bool OnSlick(Vector3 position)
		{
			Vector3 offset = position - slickCenter;
			return slickLeft > 0f && Mathf.Abs(offset.y) < 3f &&
				IceSpill.Contains(Vector3.Dot(offset, Vector3.Cross(Vector3.up, slickForward)) / IceSpill.SlickWidthScale,
					Vector3.Dot(offset, slickForward) / IceSpill.SlickLengthScale);
		}

		internal void Build(Shader shader, TrackManager trackManager, Transform tractor, Transform roofHand, Transform roofCover)
		{
			manager = trackManager;
			chip = new Mesh { name = "Workshop particle" };
			chip.vertices = new[] { Vector3.up, Vector3.down, Vector3.forward, Vector3.right, Vector3.back, Vector3.left };
			chip.triangles = new[] { 0, 2, 3, 0, 3, 4, 0, 4, 5, 0, 5, 2, 1, 3, 2, 1, 4, 3, 1, 5, 4, 1, 2, 5 };
			chip.RecalculateNormals();
			assets.Add(chip);
			flame = Emitter("Blast fireball", MakeMaterial(shader, new Color(1f, 0.39f, 0.07f), 2.8f), 22f, 0.44f, 8.4f, -0.20f);
			sparks = Emitter("Blast sparks", MakeMaterial(shader, new Color(1f, 0.68f, 0.22f), 3f), 46f, 0.72f, 0.96f, 1.1f);
			smoke = Emitter("Blast smoke", MakeMaterial(shader, new Color(0.24f, 0.27f, 0.33f), 0.1f), 12f, 1.7f, 6.4f, -0.38f);
			frost = Emitter("Frost burst", MakeMaterial(shader, new Color(0.63f, 0.87f, 1f), 0.7f), 11f, 1.25f, 1.15f, 0.25f);
			coverOrb = new GameObject("Roof Yeti barrier orb").transform;
			coverOrb.SetParent(roofHand, false);
			coverOrb.localPosition = new Vector3(0f, 0.54f, 0f);
			coverOrb.gameObject.AddComponent<MeshFilter>().sharedMesh = chip;
			MeshRenderer orbRenderer = coverOrb.gameObject.AddComponent<MeshRenderer>();
			orbRenderer.sharedMaterial = MakeMaterial(shader, new Color(0.22f, 0.65f, 1f), 3.5f);
			orbRenderer.shadowCastingMode = ShadowCastingMode.Off;
			coverOrb.gameObject.SetActive(false);
			coverSnow = Emitter("Roof Yeti barrier snow", MakeMaterial(shader, new Color(0.86f, 0.96f, 1f), 1.2f),
				14f, 0.85f, 1.35f, 0.45f);
			var coverMain = coverSnow.main;
			coverMain.simulationSpace = ParticleSystemSimulationSpace.Custom;
			coverMain.customSimulationSpace = roofCover;
			var coverShape = coverSnow.shape;
			coverShape.shapeType = ParticleSystemShapeType.Sphere;
			coverShape.radius = 2.8f;
			breath = Emitter("Yeti frost breath", MakeMaterial(shader, new Color(0.68f, 0.87f, 1f), 1.15f), 12f, 0.65f, 0.49f, -0.08f);
			var breathShape = breath.shape;
			breathShape.shapeType = ParticleSystemShapeType.Cone;
			breathShape.radius = 0.18f;
			breathShape.angle = 17f;
			Material blueFlame = MakeMaterial(shader, new Color(0.18f, 0.58f, 1f), 3.5f);
			for (int i = 0; i < nitro.Length; i++)
			{
				ParticleSystem jet = Emitter("Nitro exhaust", blueFlame, 15f, 0.23f, 0.62f, 0f);
				jet.transform.SetParent(tractor, false);
				jet.transform.localPosition = new Vector3(i == 0 ? -1.30f : 1.30f, 4.55f, 0.95f) * BossTruck.Scale;
				jet.transform.localRotation = Quaternion.Euler(-67f, 180f, 0f);
				var main = jet.main;
				main.loop = true;
				main.simulationSpace = ParticleSystemSimulationSpace.Local;
				var shape = jet.shape;
				shape.shapeType = ParticleSystemShapeType.Cone;
				shape.radius = 0.15f;
				shape.angle = 12f;
				nitro[i] = jet;
			}
			ice = MakeMaterial(shader, new Color(0.26f, 0.71f, 0.9f), 0.45f);
			allyTracer = MakeMaterial(shader, new Color(0.55f, 0.86f, 1f), 2f);

			Mesh puddle = SpillMesh();
			slick = EffectMesh("Workshop slick", puddle, ice);
			slick.localScale = new Vector3(IceSpill.SlickWidthScale, 1f, IceSpill.SlickLengthScale);
			Material spillPaint = MakeMaterial(shader, new Color(0.48f, 0.77f, 0.93f), 0.55f);
			foreach (BarrelSpill spill in spills)
			{
				spill.Shape = EffectMesh("Barrel ice spill", puddle, spillPaint);
			}
			BuildSnowStorm(shader);

			Mesh waveMesh = WaveMesh();
			foreach (BlastWave wave in waves)
			{
				wave.Paint = MakeMaterial(shader, WaveColor, 2.5f);
				wave.Shape = EffectMesh("Barrel shock ring", waveMesh, wave.Paint);
				wave.Flash = new GameObject("Barrel blast light").AddComponent<Light>();
				wave.Flash.transform.SetParent(transform, false);
				wave.Flash.type = LightType.Point;
				wave.Flash.color = new Color(1f, 0.62f, 0.27f);
				wave.Flash.enabled = false;
			}
		}

		internal void AllyShot(Vector3 origin, Vector3 impact)
		{
			GameObject tracer = new GameObject("Workshop ally tracer");
			tracer.transform.SetParent(transform, false);
			LineRenderer line = tracer.AddComponent<LineRenderer>();
			line.sharedMaterial = allyTracer;
			line.widthMultiplier = 0.14f;
			line.positionCount = 2;
			line.SetPosition(0, origin);
			line.SetPosition(1, impact);
			Object.Destroy(tracer, 0.18f);
		}

		internal void Explosion(Vector3 center, Vector3 road, float radius, int slot = 0)
		{
			FindStockBlast();
			if (stockBlast == null)
			{
				Burst(flame, center + Vector3.up * 0.5f, 24);
				Burst(sparks, center, 48);
				Burst(smoke, center + Vector3.up, 21);
			}
			else
			{
				GameObject made = Object.Instantiate(stockBlast, center, Quaternion.identity, transform);
				made.transform.localScale = Vector3.one * 2.30f;
				Transform carParts = made.transform.Find("CarParticles");
				if (carParts != null)
				{
					carParts.gameObject.SetActive(false);
				}
				foreach (ParticleSystem particles in made.GetComponentsInChildren<ParticleSystem>())
				{
					var main = particles.main;
					// The clone has a single owner and lifetime. The stock emitters destroy themselves on stop.
					main.stopAction = ParticleSystemStopAction.None;
					particles.Stop(false, ParticleSystemStopBehavior.StopEmittingAndClear);
					main.scalingMode = ParticleSystemScalingMode.Hierarchy;
					main.startLifetimeMultiplier *= 0.75f;
					particles.Play(false);
				}
				Object.Destroy(made, 4f);
			}
			if (stockBoom != null)
			{
				SoundController.PlaySoundAtPosition(stockBoom, center, 0.8f, 25f, 500f);
			}

			BlastWave wave = waves[slot];
			wave.Shape.position = road + Vector3.up * (0.11f + 0.006f * slot);
			wave.Flash.transform.position = center + Vector3.up * 0.65f;
			wave.Flash.range = radius * 4f;
			wave.Radius = radius;
			wave.Age = 0f;
			wave.Shape.gameObject.SetActive(true);
			UpdateBlast(wave);
		}

		// Stock wreck particles and sound lookup adapted from htubdawg/HalfGripGrenade,
		// Grenade/src/Effects.cs at dc10736e97c2644e92258bfb5a0f1cae7b723556.
		private void FindStockBlast()
		{
			if (stockBlast != null && stockBoom != null)
			{
				return;
			}
			foreach (EnemyController car in manager.Enemies)
			{
				if (car == null)
				{
					continue;
				}
				if (stockBlast == null)
				{
					EnemyCarEffectController source = car.GetComponentInChildren<EnemyCarEffectController>(true);
					if (source != null)
					{
						stockBlast = source.bigExplosionEffect;
					}
				}
				if (stockBoom == null)
				{
					stockBoom = car.destroySound;
				}
				if (stockBlast != null && stockBoom != null)
				{
					break;
				}
			}
		}

		private void Update()
		{
			foreach (BlastWave wave in waves)
			{
				if (wave.Shape == null || !wave.Shape.gameObject.activeSelf) continue;
				wave.Age += Time.deltaTime;
				UpdateBlast(wave);
			}
		}

		private static void UpdateBlast(BlastWave wave)
		{
			float t = Mathf.Clamp01(wave.Age / WaveDuration);
			float travel = 1f - t;
			float radius = wave.Radius * (1f - 0.82f * travel * travel);
			float fade = 1f - Mathf.SmoothStep(0f, 1f, (t - 0.3f) / 0.7f);
			wave.Shape.localScale = new Vector3(radius, 1f, radius);
			wave.Paint.color = Color.Lerp(new Color(0.16f, 0.20f, 0.27f), WaveColor, fade);
			wave.Paint.SetColor("_EmissionColor", WaveColor * (2.5f * fade * fade));
			wave.Shape.gameObject.SetActive(t < 1f);

			float light = 1f - Mathf.Clamp01(wave.Age / FlashDuration);
			wave.Flash.intensity = 25f * light * light;
			wave.Flash.enabled = light > 0f;
		}
		private Mesh WaveMesh()
		{
			const int segments = 36;
			var ring = new TestRoute.Surface();
			for (int i = 0; i < segments; i++)
			{
				float a = i * 2f * Mathf.PI / segments;
				float b = (i + 1) * 2f * Mathf.PI / segments;
				Vector3 start = new Vector3(Mathf.Sin(a), 0f, Mathf.Cos(a));
				Vector3 end = new Vector3(Mathf.Sin(b), 0f, Mathf.Cos(b));
				ring.Quad(start, start * 0.89f, end, end * 0.89f);
				if (i % 4 < 2)
				{
					ring.Quad(start * 0.78f, start * 0.72f, end * 0.78f, end * 0.72f);
				}
			}
			var mesh = new Mesh { name = "Barrel shock ring" };
			mesh.SetVertices(ring.Vertices);
			mesh.SetTriangles(ring.Triangles, 0);
			mesh.RecalculateNormals();
			assets.Add(mesh);
			return mesh;
		}

		internal void Slick(Vector3 center, Vector3 forward)
		{
			slickCenter = center;
			slickForward = forward;
			slickLeft = 4f;
			Vector3 lift = center + Vector3.up * 0.075f;
			slick.SetPositionAndRotation(lift, Quaternion.LookRotation(forward));
			slick.gameObject.SetActive(true);
			Burst(frost, lift + Vector3.up, 24);
		}

		private Transform EffectMesh(string name, Mesh mesh, Material material)
		{
			var effect = new GameObject(name);
			effect.transform.SetParent(transform, false);
			effect.AddComponent<MeshFilter>().sharedMesh = mesh;
			var render = effect.AddComponent<MeshRenderer>();
			render.sharedMaterial = material;
			render.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
			render.receiveShadows = false;
			effect.SetActive(false);
			return effect.transform;
		}

		/// <summary>Keep the falling snow with the car while the clouds rotate behind it.</summary>
		private void BuildSnowStorm(Shader shader)
		{
			snowStorm = new GameObject("Local blizzard").transform;
			snowStorm.SetParent(transform, false);
			snowStorm.gameObject.SetActive(false);

			Shader unlit = Shader.Find("Universal Render Pipeline/Unlit");
			Shader snowShader = unlit != null ? unlit : shader;
			BuildSnowShells(snowShader);

			var snowfall = new GameObject("Wind-driven snowfall");
			snowfall.transform.SetParent(snowStorm, false);
			snowfall.transform.localPosition = Vector3.up * 9f;
			var flakes = snowfall.AddComponent<ParticleSystem>();
			var main = flakes.main;
			main.loop = true;
			main.duration = 1.2f;
			main.playOnAwake = true;
			main.prewarm = true;
			main.simulationSpace = ParticleSystemSimulationSpace.Local;
			main.maxParticles = 1400;
			main.startSpeed = 0f;
			main.startLifetime = new ParticleSystem.MinMaxCurve(0.55f, 1.15f);
			main.startSize = new ParticleSystem.MinMaxCurve(0.12f, 0.34f);
			main.startRotation = new ParticleSystem.MinMaxCurve(0f, 2f * Mathf.PI);

			var shape = flakes.shape;
			shape.enabled = true;
			shape.shapeType = ParticleSystemShapeType.Box;
			shape.scale = new Vector3(96f, 45f, 96f);
			var emission = flakes.emission;
			emission.rateOverTime = 1250f;
			var wind = flakes.velocityOverLifetime;
			wind.enabled = true;
			wind.space = ParticleSystemSimulationSpace.Local;
			wind.x = new ParticleSystem.MinMaxCurve(-24f, -12f);
			wind.y = new ParticleSystem.MinMaxCurve(-29f, -20f);
			wind.z = new ParticleSystem.MinMaxCurve(3f, 12f);

			var renderer = flakes.GetComponent<ParticleSystemRenderer>();
			renderer.renderMode = ParticleSystemRenderMode.Mesh;
			renderer.mesh = chip;
			renderer.sharedMaterial = MakeMaterial(snowShader, new Color(0.97f, 0.99f, 1f), 0.6f);
			renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
			renderer.receiveShadows = false;
		}

		/// <summary>Layer faint clouds so visibility drops at successive distances from the car.</summary>
		private void BuildSnowShells(Shader fallback)
		{
			const int slices = 48, rings = 24;
			int stride = slices + 1;
			var vertices = new Vector3[stride * (rings + 1)];
			var uv = new Vector2[vertices.Length];
			var colors = new Color32[vertices.Length];
			var triangles = new int[slices * rings * 6];
			int next = 0;
			for (int row = 0; row <= rings; row++)
			{
				float latitude = (row / (float)rings - 0.5f) * Mathf.PI;
				for (int column = 0; column <= slices; column++)
				{
					float longitude = column * (2f * Mathf.PI / slices);
					int i = row * stride + column;
					vertices[i] = new Vector3(Mathf.Sin(longitude) * Mathf.Cos(latitude),
						Mathf.Sin(latitude), Mathf.Cos(longitude) * Mathf.Cos(latitude));
					uv[i] = new Vector2(column / (float)slices, row / (float)rings);
					colors[i] = new Color32(255, 255, 255, 255);
					if (row < rings && column < slices)
					{
						triangles[next++] = i;
						triangles[next++] = i + stride;
						triangles[next++] = i + 1;
						triangles[next++] = i + 1;
						triangles[next++] = i + stride;
						triangles[next++] = i + stride + 1;
					}
				}
			}
			var mesh = new Mesh { name = "Inside of snowy sphere", vertices = vertices, uv = uv, colors32 = colors, triangles = triangles };
			mesh.RecalculateNormals();
			assets.Add(mesh);

			const int width = 128, height = 64;
			var texture = new Texture2D(width, height, TextureFormat.RGBA32, false)
			{
				name = "Snow whiteout",
				filterMode = FilterMode.Point,
			};
			var pixels = new Color32[width * height];
			for (int y = 0; y < height; y++)
			{
				for (int x = 0; x < width; x++)
				{
					float angle = x * (2f * Mathf.PI / width);
					float cloud = Mathf.PerlinNoise(12f + 1.4f * Mathf.Cos(angle) + y / 32f,
						12f + 1.4f * Mathf.Sin(angle) + y / 14f);
					float fleck = Mathf.PerlinNoise(x * 0.81f, y * 0.77f);
					Color32 texel = Color.Lerp(new Color(0.72f, 0.81f, 0.88f),
						new Color(0.95f, 0.97f, 1f), cloud * 0.65f + fleck * 0.35f);
					texel.a = SnowLayerAlpha;
					pixels[y * width + x] = texel;
				}
			}
			var outerTexture = new Texture2D(width, height, TextureFormat.RGBA32, false)
			{
				name = "Opaque snow whiteout",
				filterMode = FilterMode.Point,
			};
			texture.SetPixels32(pixels);
			texture.Apply(false, true);
			assets.Add(texture);
			for (int i = 0; i < pixels.Length; i++)
			{
				pixels[i].a = 255;
			}
			outerTexture.SetPixels32(pixels);
			outerTexture.Apply(false, true);
			assets.Add(outerTexture);
			Shader sprite = Shader.Find("Universal Render Pipeline/2D/Sprite-Unlit-Default");
			for (int i = 0; i < snowShells.Length; i++)
			{
				// The outside writes depth so only nearer scenery, snow and cloud layers draw over it.
				bool outer = i == snowShells.Length - 1;
				var material = new Material(outer || sprite == null ? fallback : sprite)
				{
					mainTexture = outer ? outerTexture : texture,
					renderQueue = outer ? (int)RenderQueue.Geometry : (int)RenderQueue.Transparent + snowShells.Length - i,
				};
				if (!outer && sprite == null && material.HasProperty("_Surface"))
				{
					material.SetOverrideTag("RenderType", "Transparent");
					material.SetFloat("_Surface", 1f);
					material.SetFloat("_SrcBlend", (float)BlendMode.SrcAlpha);
					material.SetFloat("_DstBlend", (float)BlendMode.OneMinusSrcAlpha);
					material.SetFloat("_ZWrite", 0f);
					material.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
				}
				assets.Add(material);

				Transform shell = EffectMesh("Snow cloud layer", mesh, material);
				shell.SetParent(snowStorm, false);
				shell.localScale = Vector3.one * SnowRadii[i];
				shell.gameObject.SetActive(true);
				snowShells[i] = shell;
			}
		}

		private Mesh SpillMesh()
		{
			int count = IceSpill.Rim.Length;
			var vertices = new Vector3[count + 1];
			var triangles = new int[count * 3];
			for (int i = 0; i < count; i++)
			{
				var (x, z) = IceSpill.Rim[i];
				vertices[i + 1] = new Vector3(x, 0f, z);
				triangles[i * 3 + 1] = i + 1;
				triangles[i * 3 + 2] = (i + 1) % count + 1;
			}
			var mesh = new Mesh { name = "Ice spill outline", vertices = vertices, triangles = triangles };
			mesh.RecalculateNormals();
			assets.Add(mesh);
			return mesh;
		}

		internal void FreezeSpill(Vector3 center, Vector3 forward, float distance, int slot)
		{
			BarrelSpill spill = spills[slot];
			spill.Center = center;
			spill.Forward = forward;
			spill.Right = Vector3.Cross(Vector3.up, forward);
			spill.Distance = distance;
			spill.Left = IceSpill.Life;
			spill.Shape.SetPositionAndRotation(center + Vector3.up * (0.085f + 0.006f * slot), Quaternion.LookRotation(forward));
			spill.Shape.gameObject.SetActive(true);
			Burst(frost, center + Vector3.up, 18);
		}

		internal void FrostBreath(Vector3 mouth, Vector3 direction)
		{
			breath.transform.rotation = Quaternion.LookRotation(direction);
			Burst(breath, mouth, 27);
		}

		internal void PoseRoofBarrier(BossBrain brain, BossTruck truck)
		{
			float age = brain.RoofCoverAge;
			bool visible = truck.RoofSeated && brain.FormingRoofCover && age < BossBrain.UnderhandRelease;
			if (coverOrb.gameObject.activeSelf != visible) coverOrb.gameObject.SetActive(visible);
			if (visible)
			{
				float charge = Mathf.SmoothStep(0f, 1f, age / BossBrain.UnderhandRelease);
				coverOrb.localScale = Vector3.one * Mathf.Lerp(0.16f, 1.05f, charge);
				coverOrb.localRotation = Quaternion.Euler(age * 130f, age * 270f, 20f);
			}
			if (!coverSnowPlayed && truck.RoofSeated && brain.RoofCover && brain.FormingRoofCover)
			{
				coverSnowPlayed = true;
				Burst(coverSnow, truck.RoofCoverCenter, 65);
			}
		}

		internal void IcePound(Vector3 deck) => Burst(frost, deck, 15);

		internal void Shatter(Vector3 at) => Burst(frost, at, 40);

		/// <summary>The scene's lit, emissive material in a flat palette colour, for other Workshop effects.</summary>
		internal Material Paint(Shader shader, Color color, float emission) => MakeMaterial(shader, color, emission);

		internal void SetDriverIce(float amount, Vector3 position)
		{
			if (frontIce == amount) return;
			if (frontIce <= 0f && amount > 0f) Burst(frost, position + Vector3.up, 24);
			frontIce = amount;
			DrawWhiteout();
		}

		internal void ClearDriverIce()
		{
			SetDriverIce(0f, default);
		}

		/// <summary>
		/// The race is over for this driver: lift the snow and frost whiteout and the front ice. Their countdowns only run while the chase
		/// drives, so without this a hit in the last three seconds would leave the screen white.
		/// </summary>
		internal void ClearDriverView()
		{
			if (snowLeft <= 0f && frostLeft <= 0f && frontIce <= 0f)
			{
				return;
			}
			snowLeft = frostLeft = 0f;
			frontIce = 0f;
			SetWhiteout(false);
		}

		/// <summary>A frost bolt caught the driver: frosted view and the ice grip for <paramref name="seconds"/>.</summary>
		internal void FrostHit(Vector3 position, float seconds)
		{
			frostLeft = Mathf.Max(frostLeft, seconds);
			Burst(frost, position + Vector3.up, 30);
			DrawWhiteout();
		}

		internal void Snow(Vector3 center, bool caught)
		{
			Burst(frost, center, 64);
			if (caught)
			{
				snowLeft = 3f;
				DrawWhiteout();
			}
		}

		private void LateUpdate()
		{
			if (snowLeft > 0f || frostLeft > 0f)
			{
				DrawWhiteout();
			}
		}

		private void DrawWhiteout()
		{
			CarControllerNew car = manager.playerCarController;
			bool active = (snowLeft > 0f || frostLeft > 0f) && car != null && car.isActiveAndEnabled;
			if (active)
			{
				snowStorm.position = car.transform.position + Vector3.up * 2f;
				float time = Time.time;
				for (int i = 0; i < snowShells.Length; i++)
				{
					float spin = SnowSpin - i * 7f;
					if ((i & 1) != 0)
					{
						spin = -spin;
					}
					snowShells[i].localRotation = Quaternion.Euler(8f + 5f * Mathf.Sin(time * 2f + i), time * spin + i * 72f, 12f);
				}
			}
			SetWhiteout(active);
		}

		/// <summary>Obscure near traffic and road geometry inside the animated cloud shell on this client.</summary>
		private void SetWhiteout(bool active)
		{
			snowStorm.gameObject.SetActive(active);
			if (!active && frontIce <= 0f)
			{
				if (fogApplied)
				{
					RenderSettings.fog = previousFog;
					RenderSettings.fogMode = previousFogMode;
					RenderSettings.fogColor = previousFogColor;
					RenderSettings.fogStartDistance = previousFogStart;
					RenderSettings.fogEndDistance = previousFogEnd;
					fogApplied = false;
				}
				return;
			}

			if (!fogApplied)
			{
				previousFog = RenderSettings.fog;
				previousFogMode = RenderSettings.fogMode;
				previousFogColor = RenderSettings.fogColor;
				previousFogStart = RenderSettings.fogStartDistance;
				previousFogEnd = RenderSettings.fogEndDistance;
				RenderSettings.fogColor = new Color(0.83f, 0.89f, 0.94f);
				RenderSettings.fogMode = FogMode.Linear;
				RenderSettings.fogStartDistance = WhiteoutFogStart;
				RenderSettings.fog = true;
				fogApplied = true;
			}
			RenderSettings.fogEndDistance = frostLeft > 0f ? FrostFogEnd : active ? SnowFogEnd : Mathf.Lerp(180f, 58f, frontIce);
		}

		internal void Tick(float dt)
		{
			foreach (BarrelSpill spill in spills)
			{
				if (spill.Left <= 0f) continue;
				spill.Left -= dt;
				if (spill.Left <= 0f) spill.Shape.gameObject.SetActive(false);
			}
			if (slickLeft > 0f)
			{
				slickLeft -= dt;
				if (slickLeft <= 0f)
				{
					slick.gameObject.SetActive(false);
				}
			}
			frostLeft = Mathf.Max(0f, frostLeft - dt);
			snowLeft = Mathf.Max(0f, snowLeft - dt);
			if (frostLeft == 0f && snowLeft == 0f && snowStorm.gameObject.activeSelf)
			{
				SetWhiteout(false);
			}
		}

		internal void Nitro(float boost)
		{
			foreach (ParticleSystem jet in nitro)
			{
				var emission = jet.emission;
				emission.enabled = boost > 0f;
				emission.rateOverTime = 140f * boost;
				if (boost > 0f && !jet.isPlaying)
				{
					jet.Play();
				}
			}
		}

		private ParticleSystem Emitter(string name, Material material, float speed, float lifetime, float size, float gravity)
		{
			GameObject emitter = new GameObject(name);
			emitter.transform.SetParent(transform, false);
			emitter.SetActive(false);
			ParticleSystem particles = emitter.AddComponent<ParticleSystem>();
			var main = particles.main;
			main.playOnAwake = false;
			main.loop = false;
			main.simulationSpace = ParticleSystemSimulationSpace.World;
			main.startSpeed = new ParticleSystem.MinMaxCurve(speed * 0.45f, speed);
			main.startLifetime = new ParticleSystem.MinMaxCurve(lifetime * 0.6f, lifetime);
			main.startSize = new ParticleSystem.MinMaxCurve(size * 0.4f, size);
			main.gravityModifier = gravity;
			var emission = particles.emission;
			emission.enabled = false;
			var shape = particles.shape;
			shape.shapeType = ParticleSystemShapeType.Hemisphere;
			shape.radius = 0.75f;
			emitter.transform.localRotation = Quaternion.Euler(-90f, 0f, 0f);
			var scale = particles.sizeOverLifetime;
			scale.enabled = true;
			scale.size = new ParticleSystem.MinMaxCurve(1f, new AnimationCurve(
				new Keyframe(0f, 0.6f), new Keyframe(0.25f, 1f), new Keyframe(1f, 0f)));
			var renderer = emitter.GetComponent<ParticleSystemRenderer>();
			renderer.renderMode = ParticleSystemRenderMode.Mesh;
			renderer.mesh = chip;
			renderer.sharedMaterial = material;
			emitter.SetActive(true);
			return particles;
		}

		private static void Burst(ParticleSystem system, Vector3 center, int count)
		{
			system.transform.position = center;
			system.Emit(count);
			system.Play();
		}

		private Material MakeMaterial(Shader shader, Color color, float emission)
		{
			Material material = new Material(shader) { color = color };
			material.EnableKeyword("_EMISSION");
			material.SetColor("_EmissionColor", color * emission);
			assets.Add(material);
			return material;
		}

		internal void Clear()
		{
			slickLeft = frostLeft = snowLeft = 0f;
			frontIce = 0f;
			breath.Clear();
			slick.gameObject.SetActive(false);
			foreach (BarrelSpill spill in spills)
			{
				spill.Left = 0f;
				spill.Shape.gameObject.SetActive(false);
			}
			SetWhiteout(false);
		}

		private void OnDisable()
		{
			if (snowStorm != null)
			{
				snowLeft = frostLeft = 0f;
				frontIce = 0f;
				SetWhiteout(false);
			}
			foreach (BlastWave wave in waves)
			{
				if (wave.Shape != null) wave.Shape.gameObject.SetActive(false);
				if (wave.Flash != null) wave.Flash.enabled = false;
			}
		}

		private void OnDestroy()
		{
			foreach (Object asset in assets)
			{
				Object.Destroy(asset);
			}
		}
	}
}

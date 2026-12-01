using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.Universal;
using Object = UnityEngine.Object;

namespace HalfGripSlapPack
{
	/// <summary>
	/// Writes packed snow/slush into the cockpit camera's depth, just outside the glass. The overlay
	/// draws in the transparent queue without depth, so transparent models behind the windshield
	/// (rain, glass, foliage, effects) would otherwise draw over it afterwards and show through.
	/// Cockpit models, the held gun and the overlay itself sit nearer the camera and are unaffected.
	/// </summary>
	public sealed class WindshieldSnowOcclusion : MonoBehaviour
	{
		/// <summary>Distance outside the glass: behind the overlay (0.006) and refraction surface (0.004) as seen from the cabin.</summary>
		internal const float Clearance = 0.0075f;
		private CarControllerNew car;
		private WiperWindshield glass;
		private WindshieldWeatherState field;
		private Mesh mesh;
		private Material material;
		private int depthPass = -1;
		private readonly List<int> triangles = new List<int>(), uploaded = new List<int>();
		private uint revision = uint.MaxValue;
		private int packed;
		private Pass pass;
		private bool initialized, subscribed;
		private float nextDiagnostic;

		/// <summary>Builds the static pixel-corner grid on the real glass and a depth-only material.</summary>
		internal void Initialize(CarControllerNew car, WiperWindshield glass, WindshieldWeatherState field, List<Object> owned)
		{
			this.car = car; this.glass = glass; this.field = field;
			Shader shader = Shader.Find("Universal Render Pipeline/Lit");
			if (!shader || !shader.isSupported) throw new NotSupportedException("URP Lit is unavailable for the depth-only snow mask.");
			// Plain opaque Lit: its keyword-free DepthOnly variant is the one every stock opaque uses.
			material = new Material(shader) { name = "SlapPack packed-snow depth" }; owned.Add(material);
			material.SetFloat("_Cull", (float)CullMode.Off);
			depthPass = material.FindPass("DepthOnly");
			if (depthPass < 0) throw new NotSupportedException("URP Lit has no DepthOnly pass.");
			int width = WindshieldWeatherState.Width, height = WindshieldWeatherState.Height;
			var corners = new Vector3[(width + 1) * (height + 1)];
			for (int y = 0; y <= height; y++)
				for (int x = 0; x <= width; x++)
					corners[y * (width + 1) + x] = glass.Surface(new PanePoint(field.MinX + field.SpanX * x / width, field.MinY + field.SpanY * y / height), Clearance);
			mesh = new Mesh { name = "SlapPack packed-snow depth mask", indexFormat = IndexFormat.UInt32 }; owned.Add(mesh);
			mesh.MarkDynamic();
			mesh.vertices = corners;
			mesh.RecalculateBounds();
			pass = new Pass(this);
			initialized = true; Subscribe();
		}

		private void Subscribe()
		{
			if (!initialized || subscribed) return;
			RenderPipelineManager.beginCameraRendering += BeginCamera; subscribed = true;
		}

		/// <summary>Refreshes the mask only when the 20 Hz field changes.</summary>
		private void Refresh()
		{
			if (revision == field.Revision) return;
			revision = field.Revision;
			packed = field.PackedTriangles(triangles);
			// Most field steps leave the packed set alone (only wiping and new cover change it): skip the index upload then.
			if (Same(triangles, uploaded)) return;
			mesh.SetTriangles(triangles, 0, false);
			uploaded.Clear(); uploaded.AddRange(triangles);
		}

		private static bool Same(List<int> a, List<int> b)
		{
			if (a.Count != b.Count) return false;
			for (int i = 0; i < a.Count; i++) if (a[i] != b[i]) return false;
			return true;
		}

		/// <summary>Queues the mask only for the player's cockpit world camera while some snow is packed.</summary>
		private void BeginCamera(ScriptableRenderContext context, Camera camera)
		{
			if (!ChassisCompatibility.AllowsAdditions || !car || camera != car.fpvCamera || !camera.isActiveAndEnabled) return;
			if (!glass.Source || !glass.Source.gameObject.activeInHierarchy) return;
			UniversalAdditionalCameraData data = camera.GetComponent<UniversalAdditionalCameraData>();
			if (!data || data.renderType != CameraRenderType.Base || camera.stereoEnabled) return;
			Refresh();
			if (ModLog.Verbose && Time.unscaledTime >= nextDiagnostic)
			{
				nextDiagnostic = Time.unscaledTime + 5;
				ModLog.Info("Packed-snow depth mask: packed pixels=" + packed + ", graph records=" + pass.Records + ", depth submissions=" + pass.Submissions + ".");
			}
			if (packed == 0) return;
			pass.Model = car.transform.localToWorldMatrix;
			data.scriptableRenderer.EnqueuePass(pass);
		}

		private void OnEnable() { Subscribe(); }

		private void OnDisable()
		{
			if (subscribed) RenderPipelineManager.beginCameraRendering -= BeginCamera;
			subscribed = false;
		}

		/// <summary>Draws the mask with Lit's DepthOnly pass into the existing camera depth, after sky and before transparents.</summary>
		private sealed class Pass : ScriptableRenderPass
		{
			private sealed class PassData { internal Pass Owner; internal Mesh Mesh; internal Material Material; internal int ShaderPass; internal Matrix4x4 Model; }
			private readonly WindshieldSnowOcclusion owner;
			internal Matrix4x4 Model;
			internal long Records { get; private set; }
			internal long Submissions { get; private set; }

			internal Pass(WindshieldSnowOcclusion owner)
			{
				this.owner = owner;
				renderPassEvent = (RenderPassEvent)((int)RenderPassEvent.AfterRenderingSkybox - 1);
			}

			public override void RecordRenderGraph(RenderGraph graph, ContextContainer frameData)
			{
				if (!owner || !owner.car) return;
				UniversalCameraData cameraData = frameData.Get<UniversalCameraData>();
				if (cameraData.camera != owner.car.fpvCamera) return;
				UniversalResourceData resources = frameData.Get<UniversalResourceData>();
				if (!resources.activeDepthTexture.IsValid()) return;
				Records++;
				using (IRasterRenderGraphBuilder builder = graph.AddRasterRenderPass<PassData>("SlapPack packed-snow depth mask", out PassData data))
				{
					data.Owner = this; data.Mesh = owner.mesh; data.Material = owner.material; data.ShaderPass = owner.depthPass; data.Model = Model;
					builder.SetRenderAttachmentDepth(resources.activeDepthTexture, AccessFlags.ReadWrite);
					builder.AllowPassCulling(false);
					builder.SetRenderFunc((PassData d, RasterGraphContext context) =>
					{
						if (!d.Mesh || !d.Material) return;
						context.cmd.DrawMesh(d.Mesh, d.Model, d.Material, 0, d.ShaderPass);
						d.Owner.Submissions++;
					});
				}
			}
		}
	}
}

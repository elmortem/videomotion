using Newtonsoft.Json.Linq;

namespace VideoMotion
{
	public static class ComfyGraph
	{
		public static JObject Build(string video, double start, double duration, string signature, string prefix, MotionSettings settings)
		{
			var graph = new JObject
			{
				["1"] = Node("VideoMotionFrames", new JObject { ["video"] = video, ["start"] = start, ["duration"] = duration, ["fps"] = settings.Fps, ["resolution"] = settings.Resolution, ["source_signature"] = signature }),
				["2"] = Node("SAM3DBody_Loader", new JObject { ["model_file"] = "sam_3d_body_dinov3_bf16.safetensors" }),
				["3"] = Node("UNETLoader", new JObject { ["unet_name"] = "rt_detr_v4-x-hgnet_fp32.safetensors", ["weight_dtype"] = "default" }),
				["4"] = Node("RTDETR_detect", new JObject { ["model"] = Link("3", 0), ["image"] = Link("1", 0), ["threshold"] = 0.4, ["class_name"] = "person", ["max_detections"] = 10 }),
				["5"] = Node("VideoMotionSelectPerson", new JObject { ["bboxes"] = Link("4", 0), ["images"] = Link("1", 0) }),
				["6"] = Node("LoadMoGeModel", new JObject { ["model_name"] = "moge_2_vitl_normal_fp16.safetensors" }),
				["7"] = Node("MoGeInference", new JObject { ["moge_model"] = Link("6", 0), ["image"] = Link("1", 2), ["resolution_level"] = 7, ["fov_x_degrees"] = 0, ["batch_size"] = 1, ["force_projection"] = true, ["apply_mask"] = true, ["refine_steps"] = 0 }),
				["8"] = Node("MoGeGeometryToFOV", new JObject { ["moge_geometry"] = Link("7", 0), ["axis"] = "vertical", ["unit"] = "degrees" }),
				["9"] = Node("SAM3DBody_Predict", new JObject { ["sam3d_body_model"] = Link("2", 0), ["image"] = Link("1", 0), ["bboxes"] = Link("5", 0), ["run_hand_refinement"] = settings.RefineHands, ["batch_size"] = settings.BatchSize }),
				["10"] = Node("VideoMotionSave", new JObject { ["pose"] = Link("9", 0), ["model"] = Link("2", 0), ["timing"] = Link("1", 1), ["prefix"] = prefix })
			};
			JToken fov = settings.ManualFov > 0 ? new JValue(settings.ManualFov) : Link("8", 0);
			graph["9"]["inputs"]["fov"] = fov.DeepClone();
			graph["10"]["inputs"]["fov"] = fov.DeepClone();
			return graph;
		}

		private static JObject Node(string type, JObject inputs) => new JObject { ["class_type"] = type, ["inputs"] = inputs };
		private static JArray Link(string node, int slot) => new JArray(node, slot);
	}
}

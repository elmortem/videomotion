import os
import json
import tempfile

import av
import numpy as np
import torch
import folder_paths
import comfy.model_management
import comfy.utils
from aiohttp import web
from server import PromptServer

from comfy_extras.sam3d_body.export.glb_shared import Rig, global_skel_state_from_pose_data


@PromptServer.instance.routes.get("/video_motion/status")
async def video_motion_status(request):
	return web.json_response({"version": 1, "managed": os.environ.get("VIDEO_MOTION_HOME", ""), "pid": os.getpid()})


class VideoMotionFrames:
	@classmethod
	def INPUT_TYPES(cls):
		return {"required": {
			"video": ("STRING", {"default": ""}),
			"start": ("FLOAT", {"default": 0.0, "min": 0.0}),
			"duration": ("FLOAT", {"default": 5.0, "min": 0.01, "max": 60.0}),
			"fps": ("INT", {"default": 30, "min": 1, "max": 120}),
			"resolution": ("INT", {"default": 960, "min": 256, "max": 1920}),
			"source_signature": ("STRING", {"default": ""})}}

	RETURN_TYPES = ("IMAGE", "VIDEO_MOTION_TIMING", "IMAGE")
	RETURN_NAMES = ("images", "timing", "reference")
	FUNCTION = "load"
	CATEGORY = "Video Motion Studio"

	@classmethod
	def IS_CHANGED(cls, **kwargs):
		return kwargs["source_signature"]

	def load(self, video, start, duration, fps, resolution, source_signature):
		root = os.path.realpath(folder_paths.get_input_directory())
		path = os.path.realpath(os.path.join(root, video))
		if os.path.commonpath([root, path]) != root or not os.path.isfile(path):
			raise ValueError("Video must be a file inside the ComfyUI input directory.")
		count = max(1, int(np.floor(duration * fps + 0.00001)))
		targets = start + np.arange(count, dtype=np.float64) / fps
		images = []
		actual = []
		with av.open(path) as container:
			stream = container.streams.video[0]
			origin = float(stream.start_time * stream.time_base) if stream.start_time is not None else 0.0
			container.seek(max(0, int((start + origin) / float(stream.time_base))), stream=stream, backward=True)
			def convert(entry):
				if entry[2] is None:
					width, height = entry[0].width, entry[0].height
					scale = min(1.0, resolution / max(width, height))
					entry[2] = entry[0].reformat(width=max(2, int(width * scale)), height=max(2, int(height * scale)), format="rgb24").to_ndarray()
				return entry[2]

			previous = None
			index = 0
			for frame in container.decode(stream):
				comfy.model_management.throw_exception_if_processing_interrupted()
				if frame.pts is None:
					continue
				current = [frame, float(frame.pts * stream.time_base) - origin, None]
				while index < count and targets[index] <= current[1]:
					use_previous = previous is not None and abs(previous[1] - targets[index]) <= abs(current[1] - targets[index])
					chosen = previous if use_previous else current
					images.append(convert(chosen))
					actual.append(chosen[1])
					index += 1
				previous = current
				if index == count:
					break
			if index < count and previous is not None and targets[-1] - previous[1] <= 1.5 / fps:
				while index < count:
					images.append(convert(previous))
					actual.append(previous[1])
					index += 1
		if len(images) != count:
			raise ValueError("Selected range extends past decodable video frames.")
		array = torch.from_numpy(np.stack(images).astype(np.float32) / 255.0)
		timing = {"start": start, "fps": fps, "actual": actual, "signature": source_signature}
		return array, timing, array[:1]


class VideoMotionSelectPerson:
	@classmethod
	def INPUT_TYPES(cls):
		return {"required": {"bboxes": ("BOUNDING_BOX",), "images": ("IMAGE",)}}

	RETURN_TYPES = ("BOUNDING_BOX",)
	FUNCTION = "select"
	CATEGORY = "Video Motion Studio"

	def select(self, bboxes, images):
		if isinstance(bboxes, dict):
			bboxes = [[bboxes]]
		elif bboxes and isinstance(bboxes[0], dict):
			bboxes = [bboxes]
		selected = []
		previous = None
		for frame in bboxes:
			people = list(frame)
			if not people:
				selected.append([])
				continue
			if previous is None:
				person = max(people, key=lambda item: item["width"] * item["height"])
			else:
				cx = previous["x"] + previous["width"] * 0.5
				cy = previous["y"] + previous["height"] * 0.5
				person = min(people, key=lambda item: (item["x"] + item["width"] * 0.5 - cx) ** 2 + (item["y"] + item["height"] * 0.5 - cy) ** 2)
			previous = person
			selected.append([person])
		return (selected,)


def vec(value):
	return {"x": float(value[0]), "y": float(value[1]), "z": float(value[2])}


def quat(value):
	return {"x": float(value[0]), "y": float(value[1]), "z": float(value[2]), "w": float(value[3])}


class VideoMotionSave:
	@classmethod
	def INPUT_TYPES(cls):
		return {"required": {
			"pose": ("MHR_POSE_DATA",), "model": ("SAM3D_BODY_MODEL",),
			"timing": ("VIDEO_MOTION_TIMING",), "fov": ("FLOAT", {"default": 50.0}),
			"prefix": ("STRING", {"default": "video_motion/capture"})}}

	RETURN_TYPES = ()
	FUNCTION = "save"
	CATEGORY = "Video Motion Studio"
	OUTPUT_NODE = True

	def save(self, pose, model, timing, fov, prefix):
		comfy.model_management.load_model_gpu(model)
		rig = Rig.from_pose_data(pose, model)
		parents = rig.parents
		roots = np.flatnonzero(parents < 0)
		if len(roots) != 1:
			raise ValueError("Expected one MHR world root.")
		world = int(roots[0])
		children = np.flatnonzero(parents == world)
		body_root = int(children[0]) if len(children) == 1 else world
		order = []

		def visit(joint):
			order.append(int(joint))
			for child in np.flatnonzero(parents == joint):
				visit(int(child))

		visit(body_root)
		mapping = {old: new for new, old in enumerate(order)}
		valid = [i for i, frame in enumerate(pose["frames"]) if len(frame) > 0]
		if not valid:
			raise ValueError("No person found in the selected range.")
		states = global_skel_state_from_pose_data(pose, valid, 0, rig.num_joints, joint_coords_y_down=rig.per_frame_y_down)
		by_frame = {frame: states[index] for index, frame in enumerate(valid)}
		bind = rig.bind_global_m
		first = pose["frames"][valid[0]][0]
		verts = rig.rest_verts_m(np.asarray(first["shape_params"], dtype=np.float32))
		joints = np.asarray(rig.lbs_joints)
		weights = np.asarray(rig.lbs_weights)
		top = np.argsort(-weights, axis=1)[:, :4]
		weights4 = np.take_along_axis(weights, top, axis=1)
		weights4 /= np.maximum(weights4.sum(axis=1, keepdims=True), 1e-8)
		joints4 = np.take_along_axis(joints, top, axis=1)
		mapped = np.array([[mapping.get(int(j), 0) for j in row] for row in joints4], dtype=np.int32)
		data = {
			"Version": 1, "CoordinateSystem": "gltf-y-up-m", "SourceSignature": timing["signature"],
			"Fps": timing["fps"], "Width": pose["image_size"][1], "Height": pose["image_size"][0], "Fov": float(fov),
			"Rig": {"Parents": [-1 if old == body_root else mapping[int(parents[old])] for old in order],
				"Names": ["Hips" if old == body_root else "Joint_%03d" % old for old in order],
				"BindPositions": [vec(bind[j, :3]) for j in order], "BindRotations": [quat(bind[j, 3:7]) for j in order],
				"Vertices": [vec(v) for v in verts], "Triangles": rig.faces.reshape(-1).tolist(),
				"SkinJoints": mapped.reshape(-1).tolist(), "SkinWeights": weights4.reshape(-1).tolist()}, "Frames": []}
		for index, frame in enumerate(pose["frames"]):
			item = {"Time": index / timing["fps"], "SourceTime": timing["actual"][index], "Valid": index in by_frame, "Positions": [], "Rotations": []}
			if index in by_frame:
				state = by_frame[index]
				translation = np.asarray(frame[0]["pred_cam_t"], dtype=np.float32) * np.array([1, -1, -1], dtype=np.float32)
				item["Positions"] = [vec(state[j, :3] + translation) for j in order]
				item["Rotations"] = [quat(state[j, 3:7]) for j in order]
			data["Frames"].append(item)
		output = os.path.realpath(folder_paths.get_output_directory())
		path = os.path.realpath(os.path.join(output, prefix + ".json"))
		if os.path.commonpath([output, path]) != output:
			raise ValueError("Output must stay inside ComfyUI output.")
		os.makedirs(os.path.dirname(path), exist_ok=True)
		with tempfile.NamedTemporaryFile(mode="w", encoding="utf-8", dir=os.path.dirname(path), delete=False) as file:
			json.dump(data, file, separators=(",", ":"), allow_nan=False)
			temporary = file.name
		os.replace(temporary, path)
		return {"ui": {"video_motion": [{"filename": os.path.basename(path), "subfolder": os.path.relpath(os.path.dirname(path), output), "type": "output"}]}}


NODE_CLASS_MAPPINGS = {"VideoMotionFrames": VideoMotionFrames, "VideoMotionSelectPerson": VideoMotionSelectPerson, "VideoMotionSave": VideoMotionSave}
NODE_DISPLAY_NAME_MAPPINGS = {"VideoMotionFrames": "Video Motion — Decode Range", "VideoMotionSelectPerson": "Video Motion — Track Person", "VideoMotionSave": "Video Motion — Save Capture"}

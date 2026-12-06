import sys
import os
import json
import base64
import io

if len(sys.argv) > 2 and os.path.isdir(sys.argv[2]):
	sys.path.insert(0, sys.argv[2])


def run():
	import av
	with av.open(sys.argv[1]) as container:
		stream = container.streams.video[0]
		stream.thread_type = "AUTO"
		fps = float(stream.average_rate or stream.guessed_rate or 30)
		duration = float(stream.duration * stream.time_base) if stream.duration is not None else float(container.duration / av.time_base)
		origin = float(stream.start_time * stream.time_base) if stream.start_time is not None else 0.0
		frames = None
		previous = None
		upcoming = None
		previous_time = -1.0
		upcoming_time = -1.0
		requested = 0.0
		while True:
			target = max(0, min(duration - 1 / max(1, fps), requested))
			buffer_start = previous_time if previous is not None else upcoming_time
			if frames is None or target < buffer_start or target > upcoming_time + 2:
				container.seek(max(0, int((target + origin) / float(stream.time_base))), stream=stream, backward=True)
				frames = iter(container.decode(stream))
				previous = upcoming = None
				previous_time = upcoming_time = -1.0
			while upcoming is None or upcoming_time < target:
				frame = next(frames, None)
				if frame is None:
					break
				if frame.pts is None:
					continue
				previous, previous_time = upcoming, upcoming_time
				upcoming = frame
				upcoming_time = float(frame.pts * stream.time_base) - origin
			if upcoming is None:
				raise ValueError("No decodable video frame at this time.")
			use_previous = previous is not None and abs(previous_time - target) <= abs(upcoming_time - target)
			selected = previous if use_previous else upcoming
			actual = previous_time if use_previous else upcoming_time
			scale = min(1.0, 960 / max(selected.width, selected.height))
			selected = selected.reformat(width=max(2, int(selected.width * scale)), height=max(2, int(selected.height * scale)), format="rgb24")
			image = io.BytesIO()
			selected.to_image().save(image, format="JPEG", quality=85)
			print(json.dumps({"duration": duration, "fps": fps, "requested": target, "time": actual, "image": base64.b64encode(image.getvalue()).decode("ascii")}, separators=(",", ":")), flush=True)
			line = sys.stdin.readline()
			if not line:
				break
			requested = float(json.loads(line)["time"])


try:
	run()
except Exception as error:
	print(json.dumps({"error": str(error)}), flush=True)
	sys.exit(1)

import os
import sys
import subprocess
import importlib.metadata

from packaging.requirements import Requirement

core, managed = sys.argv[1:3]
target = os.path.join(managed, "python-libs")
sys.path.insert(0, target)
requirements = []
with open(os.path.join(core, "requirements.txt"), encoding="utf-8") as file:
	for line in file:
		line = line.strip()
		if not line or line.startswith("#"):
			continue
		requirement = Requirement(line)
		if requirement.marker and not requirement.marker.evaluate():
			continue
		try:
			installed = importlib.metadata.version(requirement.name)
			if not requirement.specifier or installed in requirement.specifier:
				continue
		except importlib.metadata.PackageNotFoundError:
			pass
		if requirement.name in ("torch", "torchvision"):
			raise RuntimeError("The selected ComfyUI Python must already have working CUDA PyTorch.")
		requirements.append(line)
if requirements:
	subprocess.run([sys.executable, "-m", "pip", "install", "--target", target, "--upgrade"] + requirements, check=True)

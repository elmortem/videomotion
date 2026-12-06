# Component sources

No model weights or ComfyUI source are bundled in this package. The installer downloads these components from their authors' repositories; their own licences continue to apply.

| Component | Pinned revision | Source |
|---|---|---|
| ComfyUI compatible fallback | 3541246a9c997f4b8c32f9f88f3c985d02021c79 (v0.40.0) | https://github.com/Comfy-Org/ComfyUI |
| SAM 3D Body DINOv3 BF16 | 7c974aea58e062252a6cb5b6f9b7f639d545b729 | https://huggingface.co/Comfy-Org/sam-3d-body; upstream https://github.com/facebookresearch/sam-3d-body |
| MoGe 2 ViT-L FP16 | 1484985258ba7ef45c314144fcf0e90924ffbf44 | https://huggingface.co/Comfy-Org/MoGe; upstream https://github.com/microsoft/MoGe |
| RT-DETR v4 X HGNet FP32 | acb43fbe8142b54d9ebd52b720b81dd4e14c8d81 | https://huggingface.co/Comfy-Org/SDPose |

The custom `video_motion` nodes call the installed ComfyUI MHR helpers; they do not redistribute those helpers. Installation reuses the selected ComfyUI Python and CUDA stack. If the existing core lacks the required MHR helper contract, a separate pinned core and private Python dependency directory are prepared below `.video-motion`.

Downloaded filenames and SHA256 digests are pinned in `ComfyInstaller.cs`. Captured videos belong to their respective owners. The user selects local sources; the worker is bound to loopback and sends no video to a hosted inference service.

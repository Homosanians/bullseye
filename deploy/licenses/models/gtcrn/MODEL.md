# GTCRN (talk's AI noise removal)

The neural denoiser behind the talk setting "AI noise removal", run in the browser by
`web/src/audio/talk/denoise/`. Unlike the detectors beside it, it ships inside the web app's `dist/`, not through
`deploy/fetch-models.sh`.

- **File:** `web/src/audio/talk/denoise/gtcrn_simple.onnx`, 535,190 bytes, SHA-256
  `b4718df6228e7bdf1a8a435cf98f838636eb2fd331acabf86ba87c5192ebcb87`.
- **Source:** `stream/onnx_models/gtcrn_simple.onnx` from https://github.com/Xiaobin-Rong/gtcrn at commit
  `502ebfab64da7c4a9af78dcb9c6ceef1ebb01c73` (the file last changed in `9202557caa577baf2ec2220bef82ba9f4b589dc1`,
  2024-03-25). The authors' export: the streaming model (`stream/gtcrn_stream.py`) at opset 11, simplified by `onnxsim`.
- **Model:** GTCRN by Xiaobin Rong et al., "GTCRN: A Speech Enhancement Model Requiring Ultralow Computational
  Resources", ICASSP 2024: about 48 K parameters and 33 MMACs per second of 16 kHz speech.
- **Weights:** `model_trained_on_dns3.tar` from the same folder, trained on the DNS Challenge 3 data.
- **Input and output:** `mix` [1,257,1,2], one STFT frame (n_fft 512, hop 256, square-root periodic Hann window,
  16 kHz; real then imaginary); `conv_cache` [2,1,16,16,33], `tra_cache` [2,3,1,1,16] and `inter_cache` [2,1,33,16],
  zero at the start; `enh` [1,257,1,2] and the three caches `_out`, fed to the next frame.
- **Published quality:** DNS3 test set, PESQ 2.87 and DNSMOS OVRL 2.70, against RNNoise's 2.29 and 2.53 (the paper).
- **Checked here:** the authors' `stream/test_wavs/mix.wav` through Bullseye's STFT and ONNX Runtime Web matches their
  `enh_stream.wav` at 48.4 dB SNR, one hop (256 samples) later.
- **Licence:** MIT (the `LICENSE` beside this file, from the repository at the commit above; also served as
  `web/public/licenses/GTCRN-MIT.txt`). Recorded.

## The runtime that runs it

- **onnxruntime-web 1.30.0** (`web/package.json`, pinned), MIT, Microsoft (`web/public/licenses/onnxruntime-web-MIT.txt`,
  from microsoft/onnxruntime at `v1.30.0`). Its `ort-wasm-simd-threaded.wasm` (14,239,897 bytes) and the 71 kB
  `onnxruntime-web/wasm` bundle are loaded only while the setting is on.
- Its package's dependencies, per their `package.json`: flatbuffers 25.9.23 (Apache-2.0), guid-typescript 1.0.9 (ISC),
  long 5.3.2 (Apache-2.0), onnxruntime-common 1.30.0 (MIT), platform 1.3.6 (MIT), protobufjs 7.6.6 (BSD-3-Clause).

#!/usr/bin/env bash
# Downloads JARVIS's local runtimes and models from their official publishers. Safe to re-run: finished files are skipped,
# partial files resume, and nothing is written outside this project folder.
# Usage: get-models.sh [small|core|reason|voice|all]
set -u
cd "$(dirname "$0")/.." || exit 1
M=models; mkdir -p $M/{llm,asr,audio,bin,tmp}
WHAT=${1:-all}
get() { # url file
  if [ -s "$2" ]; then echo "have  $2"; return 0; fi
  echo "get   $2"
  curl -fL --retry 5 --retry-delay 5 -C - -sS -o "$2.part" "$1" && mv "$2.part" "$2" || { echo "FAIL  $2"; return 1; }
}
HF=https://huggingface.co; GH=https://github.com
LLAMA=b13435

if [[ $WHAT == small || $WHAT == core || $WHAT == all ]]; then
  S=$GH/k2-fsa/sherpa-onnx/releases/download
  get $S/asr-models/silero_vad.onnx $M/audio/silero_vad.onnx
  get $S/speech-enhancement-models/gtcrn_simple.onnx $M/audio/gtcrn_simple.onnx
  get $S/kws-models/sherpa-onnx-kws-zipformer-gigaspeech-3.3M-2024-01-01.tar.bz2 $M/tmp/kws.tar.bz2 && tar -xjf $M/tmp/kws.tar.bz2 -C $M/audio
  get $S/asr-models/sherpa-onnx-whisper-tiny.tar.bz2 $M/tmp/whisper-tiny.tar.bz2 && tar -xjf $M/tmp/whisper-tiny.tar.bz2 -C $M/audio
fi
if [[ $WHAT == core || $WHAT == all ]]; then
  S=$GH/k2-fsa/sherpa-onnx/releases/download
  get $S/tts-models/kokoro-multi-lang-v1_0.tar.bz2 $M/tmp/kokoro.tar.bz2 && tar -xjf $M/tmp/kokoro.tar.bz2 -C $M/audio
fi
if [[ $WHAT == reason || $WHAT == all ]]; then
  get $GH/ggml-org/llama.cpp/releases/download/$LLAMA/llama-$LLAMA-bin-win-cuda-13.5-x64.zip $M/tmp/llama.zip
  get $GH/ggml-org/llama.cpp/releases/download/$LLAMA/cudart-llama-bin-win-cuda-13.5-x64.zip $M/tmp/cudart.zip
  [ -f $M/bin/llama/llama-server.exe ] || { mkdir -p $M/bin/llama; unzip -oq $M/tmp/llama.zip -d $M/bin/llama; unzip -oq $M/tmp/cudart.zip -d $M/bin/llama; }
  get $HF/google/gemma-4-12B-it-qat-q4_0-gguf/resolve/main/gemma-4-12b-it-qat-q4_0.gguf $M/llm/gemma-4-12b-it-qat-q4_0.gguf
fi
if [[ $WHAT == voice || $WHAT == all ]]; then
  get $HF/ggerganov/whisper.cpp/resolve/main/ggml-large-v3-turbo-q5_0.bin $M/asr/ggml-large-v3-turbo-q5_0.bin
  get $GH/ggml-org/whisper.cpp/releases/download/b5907/whisper-bin-win-cuda-12.4.0-x64.zip $M/tmp/whisper.zip
  [ -d $M/bin/whisper ] || { mkdir -p $M/bin/whisper; unzip -oq $M/tmp/whisper.zip -d $M/bin/whisper; }
fi
echo "done  $(du -sh $M | cut -f1) in $M"; df -h . | tail -1

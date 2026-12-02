
# /// script
# requires-python = ">=3.12,<3.13"
# dependencies = ["gigaam[torch] @ https://github.com/salute-developers/GigaAM/archive/e9bbf2e773eedd217c6f0d3b89b9728c41332b7d.tar.gz"]
# ///

import argparse
import json
from pathlib import Path

import gigaam


def word_data(word):
    if isinstance(word, dict):
        return word
    return {"start": word.start, "end": word.end, "text": word.text}


def segment_data(segment):
    if isinstance(segment, dict):
        start, end = segment["boundaries"]
        return {"start": start, "end": end, "text": segment["transcription"],
                "words": [word_data(word) for word in segment.get("words") or []]}
    return {"start": segment.start, "end": segment.end, "text": segment.text,
            "words": [word_data(word) for word in segment.words or []]}


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("audio")
    parser.add_argument("output", type=Path)
    parser.add_argument("--model", default="v3_e2e_rnnt")
    parser.add_argument("--device")
    parser.add_argument("--model-directory")
    args = parser.parse_args()

    model = gigaam.load_model(args.model, device=args.device, fp16_encoder=False,
                              download_root=args.model_directory)
    result = model.transcribe_longform(args.audio, word_timestamps=True)
    if isinstance(result, dict):
        result = result["e2e"]
    segments = result if isinstance(result, list) else result.segments
    args.output.write_text(json.dumps([segment_data(segment) for segment in segments],
                                      ensure_ascii=False, allow_nan=False), encoding="utf-8")


if __name__ == "__main__":
    main()

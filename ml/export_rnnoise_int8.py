#!/usr/bin/env python3
# Copyright (C) 2026 999purple999
# SPDX-License-Identifier: GPL-3.0-or-later
# Additional permission under GNU GPL v3 section 7: see LICENSE-EXCEPTIONS.md

"""Esporta la variante RNNoise con pesi quantizzati INT8 simmetrici (per-tensor,
calibrati sui range reali dei pesi ufficiali Xiph `rnnoise10Ga_12.pth`) e
interfaccia I/O FLOAT32 per il confronto diretto su Qualcomm Hexagon HTP V81.
"""
import hashlib
import json
import os
import flatbuffers
import numpy as np
import torch
from ai_edge_litert import schema_py_generated as schema
from ai_edge_litert.interpreter import Interpreter

import export_rnnoise_litert as base
import generate_calibration_data

OUT_PATH = os.path.join(base.OUT_DIR, "rnnoise_int8.tflite")


class Int8WeightsGraphBuilder(base.TFLiteGraphBuilder):
    def __init__(self):
        super().__init__(fp16_weights=False)

    def const_int8(self, name: str, arr: np.ndarray) -> int:
        arr = np.ascontiguousarray(arr.astype(np.float32))
        max_abs = float(np.max(np.abs(arr)))
        scale = max(max_abs / 127.0, 1e-8)
        q = np.clip(np.round(arr / scale), -127, 127).astype(np.int8)
        buf_idx = self._add_buffer(q.tobytes())
        t_q = len(self.tensors)
        self.tensors.append({
            "name": name + "_int8",
            "shape": list(q.shape),
            "type": schema.TensorType.INT8,
            "buffer": buf_idx,
            "q_scale": scale,
            "q_zp": 0,
        })
        out = self.intermediate(name, list(q.shape), schema.TensorType.FLOAT32)
        self.operators.append({
            "opcode_index": self._get_opcode(schema.BuiltinOperator.DEQUANTIZE),
            "inputs": [t_q],
            "outputs": [out],
            "builtin_options_type": schema.BuiltinOptions.DequantizeOptions,
        })
        return out

    def fc(self, x: int, w: np.ndarray, b: np.ndarray, name: str, activation=schema.ActivationFunctionType.NONE) -> int:
        w_idx = self.const_int8(name + "_w", w)
        b_idx = self.const(name + "_b", b.astype(np.float32), allow_fp16=False)
        out = self.intermediate(name, [1, int(w.shape[0])])
        self.operators.append({
            "opcode_index": self._get_opcode(schema.BuiltinOperator.FULLY_CONNECTED),
            "inputs": [x, w_idx, b_idx],
            "outputs": [out],
            "builtin_options_type": schema.BuiltinOptions.FullyConnectedOptions,
            "activation": activation,
        })
        return out

    def build(self, inputs: list[int], outputs: list[int], description: str) -> bytes:
        fb = flatbuffers.Builder(1024 * 1024)
        buf_offsets = []
        for raw in self.buffers:
            data_vec = fb.CreateByteVector(raw) if len(raw) > 0 else 0
            schema.BufferStart(fb)
            if data_vec:
                schema.BufferAddData(fb, data_vec)
            buf_offsets.append(schema.BufferEnd(fb))
        schema.ModelStartBuffersVector(fb, len(buf_offsets))
        for off in reversed(buf_offsets):
            fb.PrependUOffsetTRelative(off)
        buffers_vec = fb.EndVector()

        opcode_offsets = []
        for code in self.opcodes:
            schema.OperatorCodeStart(fb)
            schema.OperatorCodeAddDeprecatedBuiltinCode(fb, min(code, 127))
            schema.OperatorCodeAddBuiltinCode(fb, code)
            schema.OperatorCodeAddVersion(fb, 1)
            opcode_offsets.append(schema.OperatorCodeEnd(fb))
        schema.ModelStartOperatorCodesVector(fb, len(opcode_offsets))
        for off in reversed(opcode_offsets):
            fb.PrependUOffsetTRelative(off)
        opcodes_vec = fb.EndVector()

        tensor_offsets = []
        for t in self.tensors:
            name_off = fb.CreateString(t["name"])
            schema.TensorStartShapeVector(fb, len(t["shape"]))
            for dim in reversed(t["shape"]):
                fb.PrependInt32(int(dim))
            shape_vec = fb.EndVector()
            q_off = 0
            if "q_scale" in t:
                schema.QuantizationParametersStartScaleVector(fb, 1)
                fb.PrependFloat32(float(t["q_scale"]))
                scale_vec = fb.EndVector()
                schema.QuantizationParametersStartZeroPointVector(fb, 1)
                fb.PrependInt64(int(t["q_zp"]))
                zp_vec = fb.EndVector()
                schema.QuantizationParametersStart(fb)
                schema.QuantizationParametersAddScale(fb, scale_vec)
                schema.QuantizationParametersAddZeroPoint(fb, zp_vec)
                q_off = schema.QuantizationParametersEnd(fb)
            schema.TensorStart(fb)
            schema.TensorAddShape(fb, shape_vec)
            schema.TensorAddType(fb, t["type"])
            schema.TensorAddBuffer(fb, t["buffer"])
            schema.TensorAddName(fb, name_off)
            if q_off:
                schema.TensorAddQuantization(fb, q_off)
            tensor_offsets.append(schema.TensorEnd(fb))
        schema.SubGraphStartTensorsVector(fb, len(tensor_offsets))
        for off in reversed(tensor_offsets):
            fb.PrependUOffsetTRelative(off)
        tensors_vec = fb.EndVector()

        op_offsets = []
        for op in self.operators:
            opt_type = op["builtin_options_type"]
            opt_off = 0
            if opt_type == schema.BuiltinOptions.ConcatenationOptions:
                schema.ConcatenationOptionsStart(fb)
                schema.ConcatenationOptionsAddAxis(fb, op["axis"])
                schema.ConcatenationOptionsAddFusedActivationFunction(fb, schema.ActivationFunctionType.NONE)
                opt_off = schema.ConcatenationOptionsEnd(fb)
            elif opt_type == schema.BuiltinOptions.SliceOptions:
                schema.SliceOptionsStart(fb)
                opt_off = schema.SliceOptionsEnd(fb)
            elif opt_type == schema.BuiltinOptions.FullyConnectedOptions:
                schema.FullyConnectedOptionsStart(fb)
                schema.FullyConnectedOptionsAddFusedActivationFunction(fb, op["activation"])
                schema.FullyConnectedOptionsAddWeightsFormat(fb, schema.FullyConnectedOptionsWeightsFormat.DEFAULT)
                opt_off = schema.FullyConnectedOptionsEnd(fb)
            elif opt_type == schema.BuiltinOptions.AddOptions:
                schema.AddOptionsStart(fb)
                schema.AddOptionsAddFusedActivationFunction(fb, schema.ActivationFunctionType.NONE)
                opt_off = schema.AddOptionsEnd(fb)
            elif opt_type == schema.BuiltinOptions.SubOptions:
                schema.SubOptionsStart(fb)
                schema.SubOptionsAddFusedActivationFunction(fb, schema.ActivationFunctionType.NONE)
                opt_off = schema.SubOptionsEnd(fb)
            elif opt_type == schema.BuiltinOptions.MulOptions:
                schema.MulOptionsStart(fb)
                schema.MulOptionsAddFusedActivationFunction(fb, schema.ActivationFunctionType.NONE)
                opt_off = schema.MulOptionsEnd(fb)
            elif opt_type == schema.BuiltinOptions.DequantizeOptions:
                schema.DequantizeOptionsStart(fb)
                opt_off = schema.DequantizeOptionsEnd(fb)

            schema.OperatorStartInputsVector(fb, len(op["inputs"]))
            for i in reversed(op["inputs"]):
                fb.PrependInt32(i)
            in_vec = fb.EndVector()

            schema.OperatorStartOutputsVector(fb, len(op["outputs"]))
            for o in reversed(op["outputs"]):
                fb.PrependInt32(o)
            out_vec = fb.EndVector()

            schema.OperatorStart(fb)
            schema.OperatorAddOpcodeIndex(fb, op["opcode_index"])
            schema.OperatorAddInputs(fb, in_vec)
            schema.OperatorAddOutputs(fb, out_vec)
            if opt_off:
                schema.OperatorAddBuiltinOptionsType(fb, opt_type)
                schema.OperatorAddBuiltinOptions(fb, opt_off)
            op_offsets.append(schema.OperatorEnd(fb))

        schema.SubGraphStartOperatorsVector(fb, len(op_offsets))
        for off in reversed(op_offsets):
            fb.PrependUOffsetTRelative(off)
        ops_vec = fb.EndVector()

        schema.SubGraphStartInputsVector(fb, len(inputs))
        for i in reversed(inputs):
            fb.PrependInt32(i)
        sg_in_vec = fb.EndVector()

        schema.SubGraphStartOutputsVector(fb, len(outputs))
        for o in reversed(outputs):
            fb.PrependInt32(o)
        sg_out_vec = fb.EndVector()

        sg_name = fb.CreateString("main")
        schema.SubGraphStart(fb)
        schema.SubGraphAddTensors(fb, tensors_vec)
        schema.SubGraphAddInputs(fb, sg_in_vec)
        schema.SubGraphAddOutputs(fb, sg_out_vec)
        schema.SubGraphAddOperators(fb, ops_vec)
        schema.SubGraphAddName(fb, sg_name)
        sg_off = schema.SubGraphEnd(fb)

        schema.ModelStartSubgraphsVector(fb, 1)
        fb.PrependUOffsetTRelative(sg_off)
        subgraphs_vec = fb.EndVector()

        desc_off = fb.CreateString(description)
        schema.ModelStart(fb)
        schema.ModelAddVersion(fb, 3)
        schema.ModelAddOperatorCodes(fb, opcodes_vec)
        schema.ModelAddSubgraphs(fb, subgraphs_vec)
        schema.ModelAddDescription(fb, desc_off)
        schema.ModelAddBuffers(fb, buffers_vec)
        model_off = schema.ModelEnd(fb)

        fb.Finish(model_off, file_identifier=b"TFL3")
        return bytes(fb.Output())


def main() -> None:
    ckpt = torch.load(base.CKPT_PATH, map_location="cpu", weights_only=False)
    sd = ckpt["state_dict"]

    g = Int8WeightsGraphBuilder()
    in_feat = g.input("features", [1, 65])
    in_c1 = g.input("conv1_state", [1, 130])
    in_c2 = g.input("conv2_state", [1, 256])
    in_g1 = g.input("gru1_state", [1, 384])
    in_g2 = g.input("gru2_state", [1, 384])
    in_g3 = g.input("gru3_state", [1, 384])

    c1_cat = g.concat([in_c1, in_feat], [1, 195], "conv1_cat")
    c1_w = sd["conv1.weight"].numpy().transpose(0, 2, 1).reshape(128, 195)
    c1_pre = g.fc(c1_cat, c1_w, sd["conv1.bias"].numpy(), "conv1_pre")
    c1_out = g.unary(schema.BuiltinOperator.TANH, c1_pre, [1, 128], "conv1_out")
    c1_state_new = g.slice(c1_cat, [0, 65], [1, 130], "conv1_state_out")

    c2_cat = g.concat([in_c2, c1_out], [1, 384], "conv2_cat")
    c2_w = sd["conv2.weight"].numpy().transpose(0, 2, 1).reshape(384, 384)
    c2_pre = g.fc(c2_cat, c2_w, sd["conv2.bias"].numpy(), "conv2_pre")
    c2_out = g.unary(schema.BuiltinOperator.TANH, c2_pre, [1, 384], "conv2_out")
    c2_state_new = g.slice(c2_cat, [0, 128], [1, 256], "conv2_state_out")

    one_const = g.const("const_one", np.ones((1, 384), dtype=np.float32))

    def add_gru(prefix: str, x_in: int, h_in: int) -> int:
        gi = g.fc(x_in, sd[f"{prefix}.weight_ih_l0"].numpy(), sd[f"{prefix}.bias_ih_l0"].numpy(), f"{prefix}_gi")
        gh = g.fc(h_in, sd[f"{prefix}.weight_hh_l0"].numpy(), sd[f"{prefix}.bias_hh_l0"].numpy(), f"{prefix}_gh")
        i_r = g.slice(gi, [0, 0], [1, 384], f"{prefix}_ir")
        i_z = g.slice(gi, [0, 384], [1, 384], f"{prefix}_iz")
        i_n = g.slice(gi, [0, 768], [1, 384], f"{prefix}_in")
        h_r = g.slice(gh, [0, 0], [1, 384], f"{prefix}_hr")
        h_z = g.slice(gh, [0, 384], [1, 384], f"{prefix}_hz")
        h_n = g.slice(gh, [0, 768], [1, 384], f"{prefix}_hn")
        r = g.unary(schema.BuiltinOperator.LOGISTIC, g.binary(schema.BuiltinOperator.ADD, i_r, h_r, [1, 384], f"{prefix}_rp"), [1, 384], f"{prefix}_r")
        z = g.unary(schema.BuiltinOperator.LOGISTIC, g.binary(schema.BuiltinOperator.ADD, i_z, h_z, [1, 384], f"{prefix}_zp"), [1, 384], f"{prefix}_z")
        n = g.unary(schema.BuiltinOperator.TANH, g.binary(schema.BuiltinOperator.ADD, i_n, g.binary(schema.BuiltinOperator.MUL, r, h_n, [1, 384], f"{prefix}_rhn"), [1, 384], f"{prefix}_np"), [1, 384], f"{prefix}_n")
        omz = g.binary(schema.BuiltinOperator.SUB, one_const, z, [1, 384], f"{prefix}_omz")
        return g.binary(schema.BuiltinOperator.ADD, g.binary(schema.BuiltinOperator.MUL, omz, n, [1, 384], f"{prefix}_t1"), g.binary(schema.BuiltinOperator.MUL, z, h_in, [1, 384], f"{prefix}_t2"), [1, 384], f"{prefix}_out")

    g1_out = add_gru("gru1", c2_out, in_g1)
    g2_out = add_gru("gru2", g1_out, in_g2)
    g3_out = add_gru("gru3", g2_out, in_g3)

    cat_all = g.concat([c2_out, g1_out, g2_out, g3_out], [1, 1536], "head_cat")
    gains = g.unary(schema.BuiltinOperator.LOGISTIC, g.fc(cat_all, sd["dense_out.weight"].numpy(), sd["dense_out.bias"].numpy(), "gains_pre"), [1, 32], "gains")
    vad = g.unary(schema.BuiltinOperator.LOGISTIC, g.fc(cat_all, sd["vad_dense.weight"].numpy(), sd["vad_dense.bias"].numpy(), "vad_pre"), [1, 1], "vad")

    data = g.build(
        inputs=[in_feat, in_c1, in_c2, in_g1, in_g2, in_g3],
        outputs=[gains, vad, c1_state_new, c2_state_new, g1_out, g2_out, g3_out],
        description="Voce Xiph RNNoise static (INT8 symmetric weights, FP32 I/O)",
    )
    with open(OUT_PATH, "wb") as f:
        f.write(data)
    print(f"Wrote {OUT_PATH} ({len(data)/1024/1024:.2f} MB)")

    feats = generate_calibration_data.generate_synthetic_features(num_frames=300)
    p8 = base.verify_against_pytorch(sd, OUT_PATH, feats, num_frames=200)

    manifest_path = os.path.join(base.BASE_DIR, "model_manifest.json")
    with open(manifest_path, "r", encoding="utf-8") as f:
        manifest = json.load(f)
    artifacts = dict(manifest.get("artifacts", {}))
    artifacts["rnnoise_int8.tflite"] = {
        "size_bytes": os.path.getsize(OUT_PATH),
        "sha256": base.sha256_file(OUT_PATH),
        "parity": p8,
    }
    manifest["artifacts"] = artifacts
    with open(manifest_path, "w", encoding="utf-8") as f:
        json.dump(manifest, f, indent=2)
        f.write("\n")
    print("Updated model_manifest.json")


if __name__ == "__main__":
    main()

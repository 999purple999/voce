#!/usr/bin/env python3
# Copyright (C) 2026 999purple999
# SPDX-License-Identifier: GPL-3.0-or-later
# Additional permission under GNU GPL v3 section 7: see LICENSE-EXCEPTIONS.md

"""Esporta i pesi ufficiali Xiph RNNoise (`rnnoise10Ga_12.pth`, SHA-256 verificato)
in modelli LiteRT (.tflite v3) a forme 100% statiche usando direttamente
`ai_edge_litert.schema_py_generated` (zero dipendenze pesanti, 100% riproducibile).

Grafo singolo-frame causale (batch=1):
  Input (6):
    0: features      [1, 65]
    1: conv1_state   [1, 130]  (2 frame precedenti x 65)
    2: conv2_state   [1, 256]  (2 frame precedenti x 128)
    3: gru1_state    [1, 384]
    4: gru2_state    [1, 384]
    5: gru3_state    [1, 384]

  Output (7):
    0: gains         [1, 32]   (sigmoid)
    1: vad           [1, 1]    (sigmoid)
    2: conv1_out_st  [1, 130]
    3: conv2_out_st  [1, 256]
    4: gru1_out_st   [1, 384]
    5: gru2_out_st   [1, 384]
    6: gru3_out_st   [1, 384]

Operatori usati (tutti primitivi e compatibili Qualcomm Hexagon HTP V81):
  CONCATENATION, SLICE, FULLY_CONNECTED, TANH, LOGISTIC, ADD, SUB, MUL
"""
import hashlib
import json
import os
import sys

import flatbuffers
import numpy as np
import torch
from ai_edge_litert import schema_py_generated as schema
from ai_edge_litert.interpreter import Interpreter

BASE_DIR = os.path.dirname(os.path.abspath(__file__))
MODEL_CACHE = os.path.abspath(os.environ.get("VOCE_MODEL_CACHE", os.path.join(BASE_DIR, ".cache")))
UPSTREAM_DIR = os.path.join(MODEL_CACHE, "upstream")
EXPECTED_SHA256 = "0a8755f8e2d834eff6a54714ecc7d75f9932e845df35f8b59bc52a7cfe6e8b37"
UPSTREAM_TAR = os.path.join(UPSTREAM_DIR, f"rnnoise_data-{EXPECTED_SHA256}.tar.gz")
CKPT_PATH = os.path.join(UPSTREAM_DIR, "rnnoise10Ga_12.pth")
OUT_DIR = os.path.abspath(os.environ.get("VOCE_EXPORT_OUT", os.path.join(BASE_DIR, "out")))


def sha256_file(path: str) -> str:
    h = hashlib.sha256()
    with open(path, "rb") as f:
        for chunk in iter(lambda: f.read(1 << 20), b""):
            h.update(chunk)
    return h.hexdigest()


class TFLiteGraphBuilder:
    def __init__(self, fp16_weights: bool = False):
        self.fp16_weights = fp16_weights
        self.buffers = [b""]  # buffer 0 must be empty
        self.tensors = []
        self.operators = []
        self.opcode_map = {}
        self.opcodes = []

    def _get_opcode(self, builtin_code: int) -> int:
        if builtin_code not in self.opcode_map:
            self.opcode_map[builtin_code] = len(self.opcodes)
            self.opcodes.append(builtin_code)
        return self.opcode_map[builtin_code]

    def _add_buffer(self, data: bytes) -> int:
        idx = len(self.buffers)
        self.buffers.append(data)
        return idx

    def input(self, name: str, shape: list[int]) -> int:
        idx = len(self.tensors)
        self.tensors.append({
            "name": name,
            "shape": shape,
            "type": schema.TensorType.FLOAT32,
            "buffer": 0,
        })
        return idx

    def intermediate(self, name: str, shape: list[int], ttype=schema.TensorType.FLOAT32) -> int:
        idx = len(self.tensors)
        self.tensors.append({
            "name": name,
            "shape": shape,
            "type": ttype,
            "buffer": 0,
        })
        return idx

    def const(self, name: str, arr: np.ndarray, allow_fp16: bool = False) -> int:
        arr = np.ascontiguousarray(arr)
        if allow_fp16 and self.fp16_weights and arr.dtype == np.float32:
            arr16 = arr.astype(np.float16)
            buf_idx = self._add_buffer(arr16.tobytes())
            t16 = len(self.tensors)
            self.tensors.append({
                "name": name + "_fp16",
                "shape": list(arr16.shape),
                "type": schema.TensorType.FLOAT16,
                "buffer": buf_idx,
            })
            out = self.intermediate(name, list(arr.shape), schema.TensorType.FLOAT32)
            self.operators.append({
                "opcode_index": self._get_opcode(schema.BuiltinOperator.DEQUANTIZE),
                "inputs": [t16],
                "outputs": [out],
                "builtin_options_type": schema.BuiltinOptions.DequantizeOptions,
            })
            return out
        buf_idx = self._add_buffer(arr.tobytes())
        ttype = schema.TensorType.INT32 if arr.dtype == np.int32 else schema.TensorType.FLOAT32
        idx = len(self.tensors)
        self.tensors.append({
            "name": name,
            "shape": list(arr.shape),
            "type": ttype,
            "buffer": buf_idx,
        })
        return idx

    def concat(self, inputs: list[int], out_shape: list[int], name: str, axis: int = 1) -> int:
        out = self.intermediate(name, out_shape)
        self.operators.append({
            "opcode_index": self._get_opcode(schema.BuiltinOperator.CONCATENATION),
            "inputs": inputs,
            "outputs": [out],
            "builtin_options_type": schema.BuiltinOptions.ConcatenationOptions,
            "axis": axis,
        })
        return out

    def slice(self, x: int, begin: list[int], size: list[int], name: str) -> int:
        b_idx = self.const(name + "_begin", np.array(begin, dtype=np.int32))
        s_idx = self.const(name + "_size", np.array(size, dtype=np.int32))
        out = self.intermediate(name, size)
        self.operators.append({
            "opcode_index": self._get_opcode(schema.BuiltinOperator.SLICE),
            "inputs": [x, b_idx, s_idx],
            "outputs": [out],
            "builtin_options_type": schema.BuiltinOptions.SliceOptions,
        })
        return out

    def fc(self, x: int, w: np.ndarray, b: np.ndarray, name: str, activation=schema.ActivationFunctionType.NONE) -> int:
        # w shape: [out_features, in_features]
        w_idx = self.const(name + "_w", w.astype(np.float32), allow_fp16=True)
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

    def unary(self, op_code: int, x: int, shape: list[int], name: str) -> int:
        out = self.intermediate(name, shape)
        self.operators.append({
            "opcode_index": self._get_opcode(op_code),
            "inputs": [x],
            "outputs": [out],
            "builtin_options_type": schema.BuiltinOptions.NONE,
        })
        return out

    def binary(self, op_code: int, a: int, b: int, shape: list[int], name: str) -> int:
        btype = {
            schema.BuiltinOperator.ADD: schema.BuiltinOptions.AddOptions,
            schema.BuiltinOperator.SUB: schema.BuiltinOptions.SubOptions,
            schema.BuiltinOperator.MUL: schema.BuiltinOptions.MulOptions,
        }[op_code]
        out = self.intermediate(name, shape)
        self.operators.append({
            "opcode_index": self._get_opcode(op_code),
            "inputs": [a, b],
            "outputs": [out],
            "builtin_options_type": btype,
        })
        return out

    def build(self, inputs: list[int], outputs: list[int], description: str) -> bytes:
        fb = flatbuffers.Builder(1024 * 1024)

        # Buffers
        buf_offsets = []
        for raw in self.buffers:
            if len(raw) > 0:
                data_vec = fb.CreateByteVector(raw)
            else:
                data_vec = 0
            schema.BufferStart(fb)
            if data_vec:
                schema.BufferAddData(fb, data_vec)
            buf_offsets.append(schema.BufferEnd(fb))
        schema.ModelStartBuffersVector(fb, len(buf_offsets))
        for off in reversed(buf_offsets):
            fb.PrependUOffsetTRelative(off)
        buffers_vec = fb.EndVector()

        # OperatorCodes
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

        # Tensors
        tensor_offsets = []
        for t in self.tensors:
            name_off = fb.CreateString(t["name"])
            schema.TensorStartShapeVector(fb, len(t["shape"]))
            for dim in reversed(t["shape"]):
                fb.PrependInt32(int(dim))
            shape_vec = fb.EndVector()
            schema.TensorStart(fb)
            schema.TensorAddShape(fb, shape_vec)
            schema.TensorAddType(fb, t["type"])
            schema.TensorAddBuffer(fb, t["buffer"])
            schema.TensorAddName(fb, name_off)
            tensor_offsets.append(schema.TensorEnd(fb))
        schema.SubGraphStartTensorsVector(fb, len(tensor_offsets))
        for off in reversed(tensor_offsets):
            fb.PrependUOffsetTRelative(off)
        tensors_vec = fb.EndVector()

        # Operators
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


def export_model(sd: dict, fp16_weights: bool, out_path: str) -> None:
    g = TFLiteGraphBuilder(fp16_weights=fp16_weights)

    in_feat = g.input("features", [1, 65])
    in_c1 = g.input("conv1_state", [1, 130])
    in_c2 = g.input("conv2_state", [1, 256])
    in_g1 = g.input("gru1_state", [1, 384])
    in_g2 = g.input("gru2_state", [1, 384])
    in_g3 = g.input("gru3_state", [1, 384])

    # Conv1: [t-2, t-1, t] flattened -> [1, 195]
    c1_cat = g.concat([in_c1, in_feat], [1, 195], "conv1_cat")
    c1_w = sd["conv1.weight"].numpy().transpose(0, 2, 1).reshape(128, 195)
    c1_b = sd["conv1.bias"].numpy()
    c1_pre = g.fc(c1_cat, c1_w, c1_b, "conv1_pre", activation=schema.ActivationFunctionType.NONE)
    c1_out = g.unary(schema.BuiltinOperator.TANH, c1_pre, [1, 128], "conv1_out")
    c1_state_new = g.slice(c1_cat, [0, 65], [1, 130], "conv1_state_out")

    # Conv2: [t-2, t-1, t] flattened -> [1, 384]
    c2_cat = g.concat([in_c2, c1_out], [1, 384], "conv2_cat")
    c2_w = sd["conv2.weight"].numpy().transpose(0, 2, 1).reshape(384, 384)
    c2_b = sd["conv2.bias"].numpy()
    c2_pre = g.fc(c2_cat, c2_w, c2_b, "conv2_pre", activation=schema.ActivationFunctionType.NONE)
    c2_out = g.unary(schema.BuiltinOperator.TANH, c2_pre, [1, 384], "conv2_out")
    c2_state_new = g.slice(c2_cat, [0, 128], [1, 256], "conv2_state_out")

    one_const = g.const("const_one", np.ones((1, 384), dtype=np.float32))

    def add_gru(prefix: str, x_in: int, h_in: int) -> int:
        w_ih = sd[f"{prefix}.weight_ih_l0"].numpy()  # (1152, 384) order (r, z, n)
        w_hh = sd[f"{prefix}.weight_hh_l0"].numpy()  # (1152, 384) order (r, z, n)
        b_ih = sd[f"{prefix}.bias_ih_l0"].numpy()    # (1152,)
        b_hh = sd[f"{prefix}.bias_hh_l0"].numpy()    # (1152,)

        gi = g.fc(x_in, w_ih, b_ih, f"{prefix}_gi")
        gh = g.fc(h_in, w_hh, b_hh, f"{prefix}_gh")

        i_r = g.slice(gi, [0, 0], [1, 384], f"{prefix}_ir")
        i_z = g.slice(gi, [0, 384], [1, 384], f"{prefix}_iz")
        i_n = g.slice(gi, [0, 768], [1, 384], f"{prefix}_in")

        h_r = g.slice(gh, [0, 0], [1, 384], f"{prefix}_hr")
        h_z = g.slice(gh, [0, 384], [1, 384], f"{prefix}_hz")
        h_n = g.slice(gh, [0, 768], [1, 384], f"{prefix}_hn")

        r_pre = g.binary(schema.BuiltinOperator.ADD, i_r, h_r, [1, 384], f"{prefix}_r_pre")
        r = g.unary(schema.BuiltinOperator.LOGISTIC, r_pre, [1, 384], f"{prefix}_r")

        z_pre = g.binary(schema.BuiltinOperator.ADD, i_z, h_z, [1, 384], f"{prefix}_z_pre")
        z = g.unary(schema.BuiltinOperator.LOGISTIC, z_pre, [1, 384], f"{prefix}_z")

        rhn = g.binary(schema.BuiltinOperator.MUL, r, h_n, [1, 384], f"{prefix}_rhn")
        n_pre = g.binary(schema.BuiltinOperator.ADD, i_n, rhn, [1, 384], f"{prefix}_n_pre")
        n = g.unary(schema.BuiltinOperator.TANH, n_pre, [1, 384], f"{prefix}_n")

        one_minus_z = g.binary(schema.BuiltinOperator.SUB, one_const, z, [1, 384], f"{prefix}_omz")
        term1 = g.binary(schema.BuiltinOperator.MUL, one_minus_z, n, [1, 384], f"{prefix}_t1")
        term2 = g.binary(schema.BuiltinOperator.MUL, z, h_in, [1, 384], f"{prefix}_t2")
        return g.binary(schema.BuiltinOperator.ADD, term1, term2, [1, 384], f"{prefix}_state_out")

    g1_out = add_gru("gru1", c2_out, in_g1)
    g2_out = add_gru("gru2", g1_out, in_g2)
    g3_out = add_gru("gru3", g2_out, in_g3)

    cat_all = g.concat([c2_out, g1_out, g2_out, g3_out], [1, 1536], "head_cat")
    gains_pre = g.fc(cat_all, sd["dense_out.weight"].numpy(), sd["dense_out.bias"].numpy(), "gains_pre")
    gains = g.unary(schema.BuiltinOperator.LOGISTIC, gains_pre, [1, 32], "gains")

    vad_pre = g.fc(cat_all, sd["vad_dense.weight"].numpy(), sd["vad_dense.bias"].numpy(), "vad_pre")
    vad = g.unary(schema.BuiltinOperator.LOGISTIC, vad_pre, [1, 1], "vad")

    data = g.build(
        inputs=[in_feat, in_c1, in_c2, in_g1, in_g2, in_g3],
        outputs=[gains, vad, c1_state_new, c2_state_new, g1_out, g2_out, g3_out],
        description=f"Voce Xiph RNNoise static ({'FP16w' if fp16_weights else 'FP32'})",
    )
    os.makedirs(os.path.dirname(out_path), exist_ok=True)
    with open(out_path, "wb") as f:
        f.write(data)
    print(f"Wrote {out_path} ({len(data)/1024/1024:.2f} MB)")


def verify_against_pytorch(sd: dict, tflite_path: str, feats: np.ndarray, num_frames: int = 200) -> dict:
    # Costruisci riferimento esatto PyTorch
    class RefRNNoise(torch.nn.Module):
        def __init__(self):
            super().__init__()
            self.conv1 = torch.nn.Conv1d(65, 128, 3, padding="valid")
            self.conv2 = torch.nn.Conv1d(128, 384, 3, padding="valid")
            self.gru1 = torch.nn.GRU(384, 384, batch_first=True)
            self.gru2 = torch.nn.GRU(384, 384, batch_first=True)
            self.gru3 = torch.nn.GRU(384, 384, batch_first=True)
            self.dense_out = torch.nn.Linear(1536, 32)
            self.vad_dense = torch.nn.Linear(1536, 1)

    ref = RefRNNoise()
    ref.load_state_dict(sd, strict=True)
    ref.eval()

    x_seq = feats[:num_frames]  # [T, 65]
    with torch.no_grad():
        c1_in = torch.from_numpy(np.vstack([np.zeros((2, 65), np.float32), x_seq])).T.unsqueeze(0)
        c1 = torch.tanh(ref.conv1(c1_in))  # [1, 128, T]
        c2_in = torch.cat([torch.zeros((1, 128, 2)), c1], dim=2)
        c2 = torch.tanh(ref.conv2(c2_in)).transpose(1, 2)  # [1, T, 384]
        g1, _ = ref.gru1(c2)
        g2, _ = ref.gru2(g1)
        g3, _ = ref.gru3(g2)
        cat = torch.cat([c2, g1, g2, g3], dim=2)
        ref_gains = torch.sigmoid(ref.dense_out(cat)).squeeze(0).numpy()
        ref_vad = torch.sigmoid(ref.vad_dense(cat)).squeeze(0).numpy()

    interp = Interpreter(model_path=tflite_path)
    interp.allocate_tensors()
    in_det = interp.get_input_details()
    out_det = interp.get_output_details()

    c1_st = np.zeros((1, 130), np.float32)
    c2_st = np.zeros((1, 256), np.float32)
    g1_st = np.zeros((1, 384), np.float32)
    g2_st = np.zeros((1, 384), np.float32)
    g3_st = np.zeros((1, 384), np.float32)

    litert_gains = np.zeros_like(ref_gains)
    litert_vad = np.zeros_like(ref_vad)

    for i in range(num_frames):
        interp.set_tensor(in_det[0]["index"], x_seq[i:i+1])
        interp.set_tensor(in_det[1]["index"], c1_st)
        interp.set_tensor(in_det[2]["index"], c2_st)
        interp.set_tensor(in_det[3]["index"], g1_st)
        interp.set_tensor(in_det[4]["index"], g2_st)
        interp.set_tensor(in_det[5]["index"], g3_st)
        interp.invoke()
        litert_gains[i] = interp.get_tensor(out_det[0]["index"])[0]
        litert_vad[i] = interp.get_tensor(out_det[1]["index"])[0]
        c1_st = interp.get_tensor(out_det[2]["index"]).copy()
        c2_st = interp.get_tensor(out_det[3]["index"]).copy()
        g1_st = interp.get_tensor(out_det[4]["index"]).copy()
        g2_st = interp.get_tensor(out_det[5]["index"]).copy()
        g3_st = interp.get_tensor(out_det[6]["index"]).copy()

    g_err = np.abs(litert_gains - ref_gains)
    v_err = np.abs(litert_vad - ref_vad)
    g_corr = float(np.corrcoef(litert_gains.ravel(), ref_gains.ravel())[0, 1])
    res = {
        "frames_tested": num_frames,
        "gains_max_abs_err": float(g_err.max()),
        "gains_rmse": float(np.sqrt(np.mean(g_err ** 2))),
        "gains_corr": g_corr,
        "vad_max_abs_err": float(v_err.max()),
        "vad_rmse": float(np.sqrt(np.mean(v_err ** 2))),
    }
    print(f"PARITY {os.path.basename(tflite_path)}: {res}")
    return res


def main() -> None:
    actual_sha = sha256_file(UPSTREAM_TAR)
    if actual_sha != EXPECTED_SHA256:
        raise RuntimeError(f"SHA-256 mismatch: {actual_sha} != {EXPECTED_SHA256}")

    import generate_calibration_data
    feats = generate_calibration_data.generate_synthetic_features(num_frames=300)

    ckpt = torch.load(CKPT_PATH, map_location="cpu", weights_only=False)
    sd = ckpt["state_dict"]

    fp32_path = os.path.join(OUT_DIR, "rnnoise_fp32.tflite")
    fp16_path = os.path.join(OUT_DIR, "rnnoise_fp16.tflite")
    export_model(sd, fp16_weights=False, out_path=fp32_path)
    export_model(sd, fp16_weights=True, out_path=fp16_path)

    p32 = verify_against_pytorch(sd, fp32_path, feats, num_frames=200)
    p16 = verify_against_pytorch(sd, fp16_path, feats, num_frames=200)

    manifest_path = os.path.join(BASE_DIR, "model_manifest.json")
    manifest = {}
    if os.path.exists(manifest_path):
        with open(manifest_path, "r", encoding="utf-8") as f:
            manifest = json.load(f)
    artifacts = dict(manifest.get("artifacts", {}))
    artifacts["rnnoise_fp32.tflite"] = {
        "size_bytes": os.path.getsize(fp32_path),
        "sha256": sha256_file(fp32_path),
        "parity": p32,
    }
    artifacts["rnnoise_fp16.tflite"] = {
        "size_bytes": os.path.getsize(fp16_path),
        "sha256": sha256_file(fp16_path),
        "parity": p16,
    }
    manifest.setdefault("schema", 2)
    manifest.update({
        "source_repo": "https://github.com/xiph/rnnoise",
        "model_archive_sha256": actual_sha,
        "checkpoint_file": "rnnoise10Ga_12.pth",
        "checkpoint_epoch": int(ckpt.get("epoch", -1)),
        "checkpoint_loss": float(ckpt.get("loss", -1.0)),
        "inputs": [
            {"name": "features", "shape": [1, 65], "dtype": "float32"},
            {"name": "conv1_state", "shape": [1, 130], "dtype": "float32"},
            {"name": "conv2_state", "shape": [1, 256], "dtype": "float32"},
            {"name": "gru1_state", "shape": [1, 384], "dtype": "float32"},
            {"name": "gru2_state", "shape": [1, 384], "dtype": "float32"},
            {"name": "gru3_state", "shape": [1, 384], "dtype": "float32"},
        ],
        "outputs": [
            {"name": "gains", "shape": [1, 32], "dtype": "float32"},
            {"name": "vad", "shape": [1, 1], "dtype": "float32"},
            {"name": "conv1_state_out", "shape": [1, 130], "dtype": "float32"},
            {"name": "conv2_state_out", "shape": [1, 256], "dtype": "float32"},
            {"name": "gru1_state_out", "shape": [1, 384], "dtype": "float32"},
            {"name": "gru2_state_out", "shape": [1, 384], "dtype": "float32"},
            {"name": "gru3_state_out", "shape": [1, 384], "dtype": "float32"},
        ],
        "artifacts": artifacts,
    })
    with open(manifest_path, "w", encoding="utf-8") as f:
        json.dump(manifest, f, indent=2)
        f.write("\n")
    print(f"Wrote {manifest_path}")


if __name__ == "__main__":
    main()

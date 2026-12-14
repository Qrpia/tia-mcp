#!/usr/bin/env python3
"""
Smoke test for TiaMcp over stdio (MCP JSON-RPC, one JSON object per line).

  python scripts/smoke_test.py path\\to\\TiaMcp.exe                      # protocol only
  python scripts/smoke_test.py TiaMcp.exe --attach                     # + attach to running TIA
  python scripts/smoke_test.py TiaMcp.exe --project C:\\copy\\P.ap20    # + open a project
      [--plc PLC_1] [--block FB_Motor] [--table "Default tag table"] [--compile] [--import file.scl]

Checks that stdout carries only valid JSON-RPC messages and that every tool answers
(a tool error is fine; a crash or garbage on stdout is not).
On Linux the exe is started through mono, which is enough for the protocol checks.
"""
import argparse
import json
import os
import subprocess
import sys
import threading
import time


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("exe")
    ap.add_argument("--attach", action="store_true")
    ap.add_argument("--project")
    ap.add_argument("--plc")
    ap.add_argument("--block")
    ap.add_argument("--table")
    ap.add_argument("--compile", action="store_true")
    ap.add_argument("--import", dest="import_file")
    ap.add_argument("--read-only", action="store_true")
    ap.add_argument("--timeout", type=float, default=600)
    args = ap.parse_args()

    cmd = [args.exe]
    if os.name != "nt":
        cmd = ["mono", args.exe]
    if args.read_only:
        cmd.append("--read-only")
    proc = subprocess.Popen(cmd, stdin=subprocess.PIPE, stdout=subprocess.PIPE, stderr=subprocess.PIPE)

    stderr_lines = []
    threading.Thread(target=lambda: [stderr_lines.append(l.decode("utf-8", "replace").rstrip()) for l in proc.stderr],
                     daemon=True).start()

    next_id = [0]
    failures = []

    def send(obj):
        proc.stdin.write((json.dumps(obj) + "\n").encode("utf-8"))
        proc.stdin.flush()

    def request(method, params=None):
        next_id[0] += 1
        rid = next_id[0]
        send({"jsonrpc": "2.0", "id": rid, "method": method, "params": params or {}})
        deadline = time.time() + args.timeout
        while time.time() < deadline:
            line = proc.stdout.readline()
            if not line:
                raise RuntimeError("server closed stdout. stderr:\n" + "\n".join(stderr_lines[-30:]))
            text = line.decode("utf-8").strip()
            if not text:
                continue
            try:
                msg = json.loads(text)
            except json.JSONDecodeError:
                failures.append("NON-JSON on stdout: " + text[:200])
                continue
            if msg.get("id") == rid:
                return msg
        raise RuntimeError(f"timeout waiting for {method}")

    def call(name, arguments=None, expect_ok=None):
        resp = request("tools/call", {"name": name, "arguments": arguments or {}})
        if "error" in resp:
            failures.append(f"{name}: JSON-RPC error {resp['error']}")
            print(f"\n=== {name} -> JSON-RPC ERROR {resp['error']}")
            return None
        result = resp["result"]
        text = "\n".join(c.get("text", "") for c in result.get("content", []))
        is_error = result.get("isError", False)
        print(f"\n=== {name} {json.dumps(arguments or {}, ensure_ascii=False)} -> {'TOOL ERROR' if is_error else 'OK'}")
        print(text[:4000] + ("\n...(truncated)" if len(text) > 4000 else ""))
        if expect_ok is True and is_error:
            failures.append(f"{name}: expected success, got error")
        return result

    try:
        init = request("initialize", {
            "protocolVersion": "2025-06-18",
            "capabilities": {},
            "clientInfo": {"name": "smoke-test", "version": "1"},
        })
        print("initialize ->", json.dumps(init.get("result", init).get("serverInfo", init), ensure_ascii=False))
        send({"jsonrpc": "2.0", "method": "notifications/initialized"})

        tools = request("tools/list")["result"]["tools"]
        names = sorted(t["name"] for t in tools)
        print("tools:", ", ".join(names))
        expected = {"tia_attach", "tia_open_project", "tia_status", "tia_save_project", "list_plcs", "list_blocks",
                    "export_block_scl", "import_scl", "compile", "list_tag_tables", "export_tag_table",
                    "export_block_xml", "import_block_xml", "list_hardware", "get_hw_attributes", "build_type_identifier", "search_hw_catalog", "set_hw_attribute",
                    "plug_module", "delete_hw_item", "create_device"}
        missing = expected - set(names)
        if missing:
            failures.append("missing tools: " + ", ".join(sorted(missing)))

        call("tia_status")
        live = False
        if args.attach:
            live = call("tia_attach", expect_ok=True) is not None
        elif args.project:
            live = call("tia_open_project", {"path": args.project}, expect_ok=True) is not None

        plc = {"plc": args.plc} if args.plc else {}
        call("list_plcs", expect_ok=live or None)
        call("list_blocks", plc, expect_ok=live or None)
        if args.block:
            call("export_block_scl", dict(plc, block=args.block), expect_ok=True)
        call("list_tag_tables", plc, expect_ok=live or None)
        call("list_hardware", expect_ok=live or None)
        r = call("build_type_identifier", {"order_number": "6ES7512-1DK01-0AB0", "firmware": "2.9"}, expect_ok=True)
        if r and "OrderNumber:6ES7 512-1DK01-0AB0/V2.9" not in r["content"][0]["text"]:
            failures.append("build_type_identifier: wrong result")
        call("build_type_identifier", {"order_number": "nonsense"})
        if args.table:
            call("export_tag_table", dict(plc, table=args.table), expect_ok=True)
        if args.import_file:
            with open(args.import_file, encoding="utf-8-sig") as f:
                call("import_scl", dict(plc, scl_text=f.read()))
        if args.compile:
            call("compile", plc)
        if not live:
            # without TIA these must come back as readable tool errors, not crashes
            call("import_scl", dict(plc, scl_text="FUNCTION_BLOCK X\nEND_FUNCTION_BLOCK"))
            call("compile", plc)
            call("tia_open_project", {"path": "C:/does/not/exist.ap20"})
            call("import_block_xml", {"xml_text": "<Document><x>", "overwrite": True})
        call("tia_status")
    finally:
        try:
            proc.stdin.close()
            proc.wait(timeout=60)
        except Exception:
            proc.kill()

    print("\n--- last stderr lines ---")
    print("\n".join(stderr_lines[-15:]))
    if failures:
        print("\nFAILED:\n  " + "\n  ".join(failures))
        sys.exit(1)
    print("\nSMOKE TEST PASSED")


if __name__ == "__main__":
    main()

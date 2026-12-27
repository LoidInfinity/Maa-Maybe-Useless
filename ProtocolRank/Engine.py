"""One match only. MMU owns difficulty selection, pact selection, result and exit."""
import argparse
import os
import re
import sys
from pathlib import Path


def watch_parent():
    import ctypes
    import msvcrt
    import threading
    import time
    # Never keep CPython's lock on stdin during imports or ADB startup.
    # The inherited read end is a private pipe, with the MAA GUI as writer.
    pipe=ctypes.c_void_p(msvcrt.get_osfhandle(0))
    peek=ctypes.windll.kernel32.PeekNamedPipe
    def parent_watch():
        while peek(pipe,None,0,None,None,None):
            time.sleep(.25)
        os._exit(125)
    threading.Thread(target=parent_watch,daemon=True).start()


def main():
    ap=argparse.ArgumentParser()
    ap.add_argument("--owned",action="store_true")
    ap.add_argument("--address",required=True)
    ap.add_argument("--bans",default="")
    ap.add_argument("--boss",default="")
    ap.add_argument("--effects",default="")
    ap.add_argument("--strategy",default="band_bonus")
    ap.add_argument("--resume-map",default=None)
    ap.add_argument("--model",default="alphaark",choices=("alphaark","alphaark_bloodwolf"))
    args=ap.parse_args()
    if not re.fullmatch(r"(?:127\.0\.0\.1:[1-9]\d{1,4}|emulator-\d{4,5})",args.address):
        raise ValueError("A local emulator address is required")
    if args.owned:
        watch_parent()
    if path := os.environ.get("MMU_MATCH_LOG"):
        sys.stdout = sys.stderr = open(path, "w", encoding="utf-8", buffering=1)
    import run_live
    # Only the image path is part of this plugin, including after reconnect.
    from agent.main import StrongholdAgentController
    select_source = StrongholdAgentController.configure_info_source
    def vision_only(self, cfg):
        return select_source(self, {"info_source": "vision"})
    StrongholdAgentController.configure_info_source = vision_only
    import Grid
    import Layers
    Grid.configure()
    Layers.configure()
    import Shop
    Shop.configure()
    # A match begins at a verified briefing in this plugin. Disable host navigation
    # unconditionally, including automatic relaunch after an unexpected disconnect.
    default_flow=run_live._auto_flow_override
    def restricted_flow(auto_next,common,**kwargs):
        nodes=default_flow(False,common,at_opening=True,play_mode="solo")
        for name in ("FlowArknightsTerminal","FlowEnterStrongholdEvent","FlowSelectSoloTab",
                     "FlowEnterSoloSim","FlowStartSimulation","FlowStartSimulationOcr",
                     "FlowDailySupply","FlowDailyCheckIn","FlowArkNotice","FlowDataSync","FlowReconnect"):
            nodes["Stronghold_"+name]={"enabled":False}
        return nodes
    run_live._auto_flow_override=restricted_flow
    run_live._at_opening_screen=lambda tasker: True
    banned=set(filter(None,args.bans.split(",")))
    if len(banned)==5 or args.boss or args.effects:
        from Waves import forecast, attach_boss, configure_layout
        configure_layout()
        # The game's grey labels are often invisible to OCR. A complete read by
        # the plugin is authoritative for this one game, across squad transitions.
        detect=StrongholdAgentController.detect_and_store_bans
        def bans(self,context,image,*,force=False):
            hit,core,additional=detect(self,context,image,force=force)
            if len(banned)==5 and (force or hit):
                self.match_banned_core=set(banned)
                for brain in self._brains.values():
                    brain.set_banned_covenants(self.match_banned_core,self.match_banned_add)
                return True,self.match_banned_core,additional
            return hit,core,additional
        StrongholdAgentController.detect_and_store_bans=bans
        get_brain=StrongholdAgentController._get_brain
        def get_match_brain(self,*params,**kwargs):
            brain=get_brain(self,*params,**kwargs)
            waves=brain.env.catalog.waves
            forecast(waves,args.effects,args.boss)
            attach_boss(brain.runner,waves)
            if len(banned)==5 and (self.match_banned_core!=banned or getattr(brain,"_mmu_pacts",None)!=banned):
                self.match_banned_core=set(banned)
                brain.set_banned_covenants(self.match_banned_core,self.match_banned_add)
                brain._mmu_pacts=frozenset(banned)
            return brain
        StrongholdAgentController._get_brain=get_match_brain
    return run_live.run_task("auto",prefer_device="adb-native",adb_address=args.address,
        prefer_hotkeys=False,play_mode="solo",auto_next=False,perception_mode="ocr",
        map_id=args.resume_map, strategy_id=None if args.strategy=="band_bonus" else args.strategy,brain_mode="onnx",model_path=args.model)


if __name__=="__main__":
    sys.exit(main())

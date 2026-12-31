"""Build the optional OperBox scanner on a private copy of the matching independent core."""
from pathlib import Path
import argparse, shutil, subprocess

parser = argparse.ArgumentParser()
parser.add_argument("source", type=Path)
parser.add_argument("deps", type=Path)
parser.add_argument("version", choices=['6.23.3','6.23.4','6.23.5','6.24.0'])
parser.add_argument("--cmake", default=r"C:\Program Files\Microsoft Visual Studio\18\Community\Common7\IDE\CommonExtensions\Microsoft\CMake\CMake\bin\cmake.exe")
args = parser.parse_args()
root = Path(__file__).resolve().parent.parent
source = args.source.resolve()
suffix = args.version[-1] if args.version.startswith("6.23.") else args.version.replace(".","")
out = root/"tools/local/deep"/("src"+suffix)
if source == out or out in source.parents or source in out.parents:
    raise ValueError("Independent source and stage required")
out.mkdir(parents=True,exist_ok=True)
if not (out/"ready").exists():
    for p in source.glob("*"):
        if p.is_file(): shutil.copyfile(p,out/p.name)
    for part in ("cmake", "3rdparty", "include", "src/MaaCore", "src/MaaUtils"):
        shutil.copytree(source/part,out/part,dirs_exist_ok=True,ignore=shutil.ignore_patterns(".git","MaaDeps","build"))
    shutil.copytree(args.deps,out/"src/MaaUtils/MaaDeps",dirs_exist_ok=True)
    (out/"ready").touch()
native = root/"DeepRecognition/Native"
def save(path,data):
    if not path.exists() or path.read_bytes()!=data:
        path.write_bytes(data)

def patch(path,*edits):
    rel="src/MaaCore/Task/"+path
    body=(source/rel).read_text(encoding='utf-8')
    for key,value in edits:
        if body.count(key)!=1: raise ValueError(f"Unknown {path} at {key}")
        body=body.replace(key,value)
    save(out/rel,body.encode())

patch("Interface/OperBoxTask.h",("virtual ~OperBoxTask() override = default;", """virtual ~OperBoxTask() override = default;
    bool set_params(const json::value& params) override;"""))
patch("Interface/OperBoxTask.cpp",("m_subtasks.emplace_back(recognition_task);\n}", """m_subtasks.emplace_back(recognition_task);
}

bool asst::OperBoxTask::set_params(const json::value& params)
{
    return std::static_pointer_cast<OperBoxRecognitionTask>(m_subtasks.back())->set_deep(params);
}"""))
patch("Miscellaneous/OperBoxRecognitionTask.h",("virtual ~OperBoxRecognitionTask() override = default;", """virtual ~OperBoxRecognitionTask() override = default;
    bool set_deep(const json::value& params);

private:
    int m_deep = 0;
    std::unordered_map<std::string, json::value> m_details;
    bool scan_detail(const OperBoxInfo& box);
    bool deep_scan();"""))
patch("Miscellaneous/OperBoxRecognitionTask.cpp",
      ('bool asst::OperBoxRecognitionTask::_run()', '#include "DeepScan.hpp"\n\nbool asst::OperBoxRecognitionTask::_run()'),
      ('bool own = m_own_opers.contains(props->name);', 'bool own = m_own_opers.contains(props->name) || m_own_opers.contains(props->id);'),
      ('bool ret = swipe_and_analyze();','''bool ret = m_deep ? deep_scan() : swipe_and_analyze();
    if (m_deep && (!ret || need_exit())) {
        return false;
    }'''),
      ('{ "rarity", box_info.rarity },\n            });','''{ "rarity", box_info.rarity },
            });
        if (m_deep) {
            auto& row = own_opers[own_opers.size() - 1];
            row["deepFields"] = m_deep;
            if (auto it = m_details.find(box_info.id); it != m_details.end()) {
                for (const auto& [key, value] : it->second.as_object()) {
                    row[key] = value;
                }
            }
        }'''))
import TrainingNative
TrainingNative.apply(root, source, out, patch, save)

for p in native.glob("*.hpp"):
    save(out/"src/MaaCore/Task/Miscellaneous"/p.name,p.read_bytes())
if not (out/"build/MaaCore.slnx").exists() and not (out/"build/CMakeCache.txt").exists():
    subprocess.run([args.cmake,"--preset","windows-x64","-DBUILD_WPF_GUI=OFF","-DBUILD_DEBUG_DEMO=OFF","-DBUILD_RESOURCE_UPDATER=OFF","-DMAA_HASH_VERSION=v"+args.version],cwd=out,check=True)
subprocess.run([args.cmake,"--build","build","--target","MaaCore","--config","Release","--","/p:CL_MPCount=8","/m:2","/nologo"],cwd=out,check=True)

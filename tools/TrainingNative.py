"""Wire the opt-in synthesis setting into a staged copy of MAA's native tasks."""


def apply(root, source, out, patch, save):
    header = "MasteryMaterials.hpp"
    save(out / "src/MaaCore/Task/OperProgress" / header,
         (root / "TrainingPlanner/Native" / header).read_bytes())

    patch("Infrast/InfrastTrainingTask.h",
          ("InfrastTrainingTask& set_continue_training(bool continue_training) noexcept;",
           """InfrastTrainingTask& set_continue_training(bool continue_training) noexcept;
    void set_mastery_synthesis(bool enabled) { m_mastery_synthesis = enabled; }"""),
          ("bool m_continue_training = false;", "bool m_continue_training = false;\n    bool m_mastery_synthesis = false;"))

    for path, marker, setter in (
        ("Interface/InfrastTask.cpp", "m_training_task_ptr->set_continue_training(continue_training);",
         'm_training_task_ptr->set_mastery_synthesis(params.get("maybe_training_synthesis", false));'),
        ("Interface/OperProgressTask.cpp", "m_process_task_ptr->set_plan(std::move(validated_plans));",
         'm_process_task_ptr->set_mastery_synthesis(params.get("maybe_training_synthesis", true), '
         'params.contains("maybe_training_synthesis"));'),
    ):
        patch(path, (marker, '''if (params.contains("maybe_training_synthesis") &&
        !params.at("maybe_training_synthesis").is<bool>()) return false;
    ''' + setter + '\n    ' + marker))

    patch("Infrast/InfrastTrainingTask.cpp",
          ('#include "InfrastTrainingTask.h"', '''#include "InfrastTrainingTask.h"
#include "Task/OperProgress/OperProgressProcessTask.h"'''),
          ("bool asst::InfrastTrainingTask::continue_train(int index)\n{", """bool asst::InfrastTrainingTask::continue_train(int index)
{
    if (m_mastery_synthesis) {
        OperProgressProcessTask mastery(m_callback, m_inst, m_task_chain);
        mastery.set_task_id(m_task_id).set_retry_times(0);
        return mastery.continue_mastery(index);
    }"""))

    path = "OperProgress/OperProgressProcessTask.cpp"
    raw = (source / "src/MaaCore/Task" / path).read_text(encoding="utf-8")
    start = raw.index('    if (run_task("OperProgress@MasterySkillSummaryRequired", 2))')
    end = raw.index('    // 材料齐备后', start)
    if raw[start:end].count("synthesize_missing_material(OperProgressAction::Mastery,") != 3:
        raise ValueError("Unsupported mastery workflow")
    patch("OperProgress/OperProgressProcessTask.h",
          ("    ResultDetail synthesize_missing_material(OperProgressAction task_type, int material_index);",
           """    ResultDetail prepare_mastery_materials();
    ResultDetail synthesize_missing_material(OperProgressAction task_type, int material_index);"""),
          ("virtual ~OperProgressProcessTask() override = default;", """virtual ~OperProgressProcessTask() override = default;
    void set_mastery_synthesis(bool enabled, bool plan)
    {
        m_mastery_synthesis = enabled;
        m_training_plan = plan;
    }
    bool continue_mastery(int index);"""),
          ("private:\n    ResultDetail execute_elite", "private:\n    bool m_mastery_synthesis = true;\n    bool m_training_plan = false;\n    bool m_training_attempted = false;\n    ResultDetail execute_elite"))
    # Preserve the stock standalone OperProgress path when the extension field is absent.
    # Once we attempt the final confirmation, even a failed re-read cannot safely free the room.
    stock = "".join("    " + line for line in raw[start:end].splitlines(True))
    patch(path, ("bool training_room_busy = false;",
                 "bool training_room_busy = false;\n    m_training_attempted = false;"),
          ("if (skill_ret == ResultDetail::TrainingRoomBusy ||",
           "if (m_training_attempted || skill_ret == ResultDetail::TrainingRoomBusy ||"),
          (raw[start:end], """    if (m_training_plan) {
        const auto ready = prepare_mastery_materials();
        if (ready != ResultDetail::Completed) return ready;
        if (need_exit()) return ResultDetail::Interrupt;
        m_training_attempted = true;
    }
    else {
""" + stock + "    }\n"), ('#include "OperProgressProcessTask.h"', '''#include "OperProgressProcessTask.h"
#include "MasteryMaterials.hpp"

asst::OperProgressProcessTask::ResultDetail asst::OperProgressProcessTask::prepare_mastery_materials()
{
    return maybe_training::prepare<ResultDetail>(
        m_mastery_synthesis,
        [&](const char* task) { return run_task(task, 2); },
        [&](int slot) { return synthesize_missing_material(OperProgressAction::Mastery, slot); },
        [&]() { return need_exit(); });
}

bool asst::OperProgressProcessTask::continue_mastery(int index)
{
    if (index < 1 || index > 3 || need_exit()) return false;
    if (!run_task("OperProgress@MasterySelectSkill" + std::to_string(index))) return false;
    const auto ready = prepare_mastery_materials();
    if (ready != ResultDetail::Completed || need_exit()) return false;
    return run_task("InfrastTrainingConfirm");
}
'''))

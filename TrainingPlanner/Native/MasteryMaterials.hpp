#pragma once

#include <array>
#include <string>

namespace asst::maybe_training
{
// One pass per mastery confirmation. A workshop trip must return to this
// same panel and clear the deficit, otherwise do not craft again or confirm.
template <typename Result, class Detect, class Craft, class Cancelled>
Result prepare(bool enabled, Detect detect, Craft craft, Cancelled cancelled)
{
    static constexpr std::array<const char*, 3> slots {
        "OperProgress@MasterySkillSummaryRequired",
        "OperProgress@MasteryMaterial1Required",
        "OperProgress@MasteryMaterial2Required",
    };
    for (int i = 0; i < 3; ++i) {
        if (cancelled()) return Result::Interrupt;
        if (!detect(slots[i])) continue;
        if (!enabled) return Result::ResourceInsufficient;
        if (cancelled()) return Result::Interrupt;
        const auto result = craft(i);
        if (result != Result::Completed) return result;
        if (cancelled()) return Result::Interrupt;
        if (detect(slots[i])) return Result::ResourceInsufficient;
    }
    if (cancelled()) return Result::Interrupt;
    if (detect("OperProgress@MasteryMaterialMissing")) return Result::ResourceInsufficient;
    return cancelled() ? Result::Interrupt : Result::Completed;
}
} // namespace asst::maybe_training

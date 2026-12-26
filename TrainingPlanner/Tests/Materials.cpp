// Standalone C++20 tests. No game or MAA installation required.
#include "../Native/MasteryMaterials.hpp"

#include <cassert>
#include <iostream>
#include <string_view>
#include <vector>

enum class Status { Completed, ResourceInsufficient, FormulaLocked, Interrupt };

struct Panel {
    int missing;
    bool still_missing = false;
    bool stop = false;
    Status result = Status::Completed;
    std::vector<int> attempts {};
    Status run(bool enabled, bool stop_after_craft = false)
    {
        return asst::maybe_training::prepare<Status>(
            enabled,
            [&](std::string_view task) {
                if (task == "OperProgress@MasterySkillSummaryRequired") return (missing & 1) != 0;
                if (task == "OperProgress@MasteryMaterial1Required") return (missing & 2) != 0;
                if (task == "OperProgress@MasteryMaterial2Required") return (missing & 4) != 0;
                assert(task == "OperProgress@MasteryMaterialMissing");
                return missing != 0;
            },
            [&](int slot) {
                attempts.push_back(slot);
                if (!still_missing) missing &= ~(1 << slot);
                stop = stop_after_craft;
                return result;
            },
            [&]() { return stop; });
    }
};

int main()
{
    for (int mask=0; mask<8; ++mask) {
        Panel off { mask };
        assert(off.run(false) == (mask ? Status::ResourceInsufficient : Status::Completed));
        assert(off.attempts.empty());
        Panel on { mask };
        assert(on.run(true) == Status::Completed);
        std::vector<int> expected;
        for (int i=0; i<3; ++i) if (mask & (1<<i)) expected.push_back(i);
        assert(on.attempts == expected);
    }
    Panel unrecognized { 8 };
    assert(unrecognized.run(true) == Status::ResourceInsufficient && unrecognized.attempts.empty());
    Panel failed { 7, true };
    assert(failed.run(true) == Status::ResourceInsufficient && failed.attempts == std::vector<int>{0});
    Panel locked { 6, false, false, Status::FormulaLocked };
    assert(locked.run(true) == Status::FormulaLocked && locked.attempts == std::vector<int>{1});
    Panel depleted { 7, false, false, Status::ResourceInsufficient };
    assert(depleted.run(true) == Status::ResourceInsufficient && depleted.attempts.size() == 1);
    Panel cancelled { 7, false, true };
    assert(cancelled.run(true) == Status::Interrupt && cancelled.attempts.empty());
    Panel partial { 7 };
    assert(partial.run(true, true) == Status::Interrupt && partial.attempts.size() == 1);
    std::cout << "OK 16 stock/toggle combinations, unknown shortage, recheck, locked, depleted, 2 cancellations\n";
}

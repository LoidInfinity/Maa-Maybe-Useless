#pragma once
#include "MaaUtils/NoWarningCV.hpp"
#include "Vision/RegionOCRer.h"
#include "Vision/Oper/OperFilesImageAnalyzer.h"

namespace asst::deep
{
constexpr int skills = 8;
constexpr int modules = 16;
struct Equipment
{
    std::string id;
    std::string type;
    int minimum;
};
struct Spec
{
    std::vector<std::string> slots;
    std::vector<Equipment> branches;
};

template <size_t N>
cv::Mat pattern(int w, int h, int scale, const char (&values)[N])
{
    cv::Mat result(h / scale, w / scale, CV_8U);
    CV_Assert(result.total() == N - 1);
    for (size_t i = 0; i < N - 1; ++i) {
        auto c = values[i];
        result.data[i] = (c <= '9' ? c - '0' : c - 'a' + 10) * 17;
    }
    return result;
}
}
#include "Marks.hpp"
#include "Roster.hpp"

namespace asst::deep
{
inline cv::Mat gray(const cv::Mat& raw)
{
    cv::Mat result;
    if (raw.cols == 1280 && raw.rows == 720 && raw.channels() == 3) {
        cv::cvtColor(raw, result, cv::COLOR_BGR2GRAY);
    }
    return result;
}

inline double score(const cv::Mat& page, const cv::Mat& mark, int x, int y, int delta = 2)
{
    cv::Rect rect(x - delta, y - delta, mark.cols + 2 * delta, mark.rows + 2 * delta);
    if (rect.x < 0 || rect.y < 0 || rect.br().x > page.cols || rect.br().y > page.rows) {
        return 0;
    }
    double best = 0;
    cv::Mat results;
    cv::matchTemplate(page(rect), mark, results, cv::TM_CCOEFF_NORMED);
    cv::minMaxLoc(results, nullptr, &best);
    return best;
}

inline bool is_list(const cv::Mat& view)
{
    return score(view, listTag, 1198, 18) > 0.79;
}

inline bool is_detail(const cv::Mat& view)
{
    // Amiya's promotion control is replaced with 升变. The skill label and
    // potential header remain fixed, including on Mechanist's expanded panel.
    return score(view, potential, 1185, 253, 5) > 0.76 &&
           (score(view, detail, 978, 251, 5) > 0.78 || score(view, rank, 1166, 361) > 0.77);
}

inline bool is_module(const cv::Mat& view)
{
    return score(view, basic, 26, 98, 4) > 0.78;
}

inline int potential_level(const cv::Mat& view)
{
    cv::Mat small;
    cv::resize(view(cv::Rect(1062, 218, 96, 88)), small, cv::Size(48, 44), 0, 0, cv::INTER_AREA);
    int best = 0, index = 0;
    double top = 0, runner = 0;
    for (const auto& shape : {pot1, pot2, pot3, pot4, pot5, pot6}) {
        ++index;
        const auto value = score(small, shape, 2, 2);
        if (value > top) {
            runner = top;
            top = value;
            best = index;
        }
        else runner = std::max(runner, value);
    }
    if (best == 6 && top < 0.96) return 0;
    return top > 0.84 && top - runner > 0.035 ? best : 0;
}

inline int skill_rank(const cv::Mat& raw, const cv::Mat& view)
{
    if (score(view, rank, 1166, 361) < 0.77) return 0;
    if (score(view, seven, 1214, 360) > 0.90) return 7;
    if (score(view, one, 1214, 360) > 0.90) return 1;
    RegionOCRer ocr(raw);
    ocr.set_task_info("OperProgress@CurrentSkillLevel");
    ocr.set_use_raw(true);
    if (ocr.analyze()) {
        const auto& text = ocr.get_result().text;
        if (text.size() == 1 && text[0] >= '1' && text[0] <= '7') return text[0] - '0';
    }
    return 0;
}

inline bool read_skills(const cv::Mat& raw, const cv::Mat& view, const Spec& spec, int elite, json::value& data)
{
    if (spec.slots.empty()) {
        data["skills"] = json::array {};
        return true;
    }
    const int level = skill_rank(raw, view);
    if (!level) return false;
    data["mainSkillLevel"] = level;
    auto items = json::array {};
    OperFilesImageAnalyzer analyzer(raw);
    for (size_t i = 0; i < spec.slots.size(); ++i) {
        if (i > static_cast<size_t>(elite)) break; // 未解锁的技能不记作专零
        int stars = 0;
        if (level == 7 && elite == 2) {
            auto found = analyzer.mastery_level(static_cast<int>(i + 1));
            if (!found) return false;
            stars = *found;
        }
        items.emplace_back(json::object { { "id", spec.slots[i] }, { "level", stars } });
    }
    data["skills"] = std::move(items);
    return true;
}

// The non-equipped row is shifted 49 px to the right. The lock on the
// artwork and MAX/upgrade marks are separate from the equip button.
inline bool top_of_modules(const cv::Mat& view)
{
    return score(view, origin, 895, 160, 64) > 0.82 || score(view, origin, 846, 160, 64) > 0.82;
}

inline int row_level(const cv::Mat& view, int y)
{
    if (score(view, locked, 625, y - 13, 60) > 0.83) return 0;
    if (score(view, maxed, 877, y + 60, 59) > 0.82) return 3;
    cv::Mat matches;
    cv::matchTemplate(view(cv::Rect(851, y - 8, 111, 151)), arrows, matches, cv::TM_CCOEFF_NORMED);
    cv::Point peak;
    double confidence = 0;
    cv::minMaxLoc(matches, nullptr, &confidence, nullptr, &peak);
    if (confidence < 0.80) return -1;
    const int x = 851 + peak.x + 174;
    const int top = y - 8 + peak.y - 148;
    const double is_one = score(view, first, x, top, 3);
    const double is_two = score(view, second, x, top, 3);
    if (is_one > 0.76 && is_one > is_two + 0.10) return 1;
    if (is_two > 0.76 && is_two > is_one + 0.10) return 2;
    return -1;
}

inline int equipped_level(const cv::Mat& view)
{
    if (score(view, modThree, 1220, 535) > 0.88) return 3;
    if (score(view, modTwo, 1220, 535) > 0.88) return 2;
    if (score(view, modOne, 1220, 535) > 0.88) return 1;
    if (score(view, modZero, 1220, 535) > 0.88) return 0;
    return -1;
}

inline void add_module(json::array& result, const Equipment& branch, int level)
{
    result.emplace_back(json::object { { "id", branch.id }, { "type", branch.type }, { "level", level } });
}
}

bool asst::OperBoxRecognitionTask::set_deep(const json::value& params)
{
    m_deep = params.get("maybe_deep", 0);
    return m_deep >= 0 && m_deep <= 31;
}

bool asst::OperBoxRecognitionTask::scan_detail(const OperBoxInfo& box)
{
    using namespace deep;
    auto& data = m_details[box.id];
    data = json::object {};
    const auto pos = roster().find(box.id);
    if (pos == roster().end()) {
        data["deepUnknown"] = true;
        return true;
    }
    const Spec& spec = pos->second;
    const bool read_rank = (m_deep & skills) && !spec.slots.empty();
    const bool read_equip = (m_deep & modules) && !spec.branches.empty() &&
                            box.elite >= 2 && box.level >= spec.branches.front().minimum;
    if ((m_deep & skills) && !read_rank) data["skills"] = json::array {};
    if ((m_deep & modules) && !read_equip) data["equips"] = json::array {};
    if (!read_equip && !read_rank) return true;

    cv::Mat raw, view;
    auto wait = [&](auto judge, int delay) {
        if (!sleep(delay)) return false;
        for (int i = 0; i < 12 && !need_exit(); ++i) {
            raw = ctrler()->get_image();
            view = gray(raw);
            if (judge(view)) return true;
            if (!sleep(170)) break;
        }
        return false;
    };
    auto tap = [&](int x, int y) { return !need_exit() && ctrler()->click(Point(x, y)); };
    auto transition = [&](auto from, auto to, int x, int y, int wait_ms) {
        for (int n = 0; n < 3; ++n) {
            if (n > 0 && !from(view)) return false;
            if (!tap(x, y)) return false;
            if (wait(to, wait_ms)) return true;
        }
        return false;
    };

    if (!transition(is_list, is_detail, box.rect.x + 56, box.rect.y + 117, 685)) {
        LogError << "DeepRecognition: unexpected detail page" << box.id;
        return false;
    }
    // A failed match defaults to one, and a small card may confuse a
    // complete star with a partial one. Require colour evidence for a
    // correction and a very close full-star match to override a positive.
    if ((m_deep & 1) && box.potential < 6) {
        const auto arm = cv::mean(raw(cv::Rect(1093, 250, 4, 4)));
        if (arm[0] > 207 && arm[1] > 132) {
            const auto p = potential_level(view);
            if (p == 6 || (box.potential == 1 && p >= 2)) data["potential"] = p;
        }
    }
    if (read_rank) {
        // The header may match during a fade while the mastery dots are
        // still too dim. Require two agreeing readings for promoted skills.
        std::string previous;
        bool accepted = false;
        for (int n = 0; n < 4; ++n) {
            if (n && !wait(is_detail, 220)) return false;
            json::value candidate = json::object {};
            if (!read_skills(raw, view, spec, box.elite, candidate)) {
                previous.clear();
                continue;
            }
            const auto current = candidate.to_string();
            if (box.elite < 2 || previous == current) {
                data["skills"] = candidate.at("skills");
                data["mainSkillLevel"] = candidate.at("mainSkillLevel");
                accepted = true;
                break;
            }
            previous = current;
        }
        if (!accepted) data["deepSkillUnknown"] = true;
    }

    if (read_equip) {
        auto result = json::array {};
        const auto& branches = spec.branches;
        auto has_management = [&]() {
            return score(view, stage, 1162, 538) >= 0.75 && score(view, manage, 1170, 570) >= 0.74;
        };
        if (!has_management() && !wait(is_detail, 280)) return false;
        if (!has_management()) {
            data["deepEquipUnknown"] = true;
        }
        else if (branches.size() == 1 && equipped_level(view) > 0) {
            add_module(result, branches.front(), equipped_level(view));
        }
        else {
            // Enter on the emblem only. Never touch a row, a plus or an unlock control.
            if (!transition(is_detail, is_module, 1106, 551, 680)) return false;
            auto scroll = [&](int from, int to) {
                return !need_exit() && is_module(view) &&
                    ctrler()->swipe(Point(1030, from), Point(1030, to), 410) && wait(is_module, 1020);
            };
            // A three-branch list can start at the equipped bottom entry.
            // Verify its origin instead of assuming the first swipe took.
            for (int n = 0; n < 3 && !top_of_modules(view); ++n) {
                if (!scroll(109, 663)) return false;
            }
            std::vector<int> levels(branches.size(), -1);
            if (top_of_modules(view)) {
                levels[0] = row_level(view, 486);
                if (branches.size() > 1) {
                    for (int n = 0; n < 3; ++n) {
                        if (!scroll(641, 93)) return false;
                        if (top_of_modules(view)) continue;
                        // With three branches one short drag can put the
                        // middle entry at the bottom. Confirm the end stop.
                        if (branches.size() == 3 && n == 0) continue;
                        levels.back() = row_level(view, 486);
                        if (branches.size() == 3) levels[1] = row_level(view, 195);
                        if (levels.back() >= 0 && (branches.size() != 3 || levels[1] >= 0)) break;
                    }
                }
            }
            for (size_t i = 0; i < branches.size(); ++i) {
                if (levels[i] < 0) data["deepEquipUnknown"] = true;
                else add_module(result, branches[i], levels[i]);
            }
            if (!transition(is_module, is_detail, 51, 38, 565)) return false;
        }
        if (!result.empty() || !data.contains("deepEquipUnknown")) data["equips"] = std::move(result);
    }
    LogInfo << "DeepRecognition" << box.name << box.id << data.to_string();
    return is_detail(view) && transition(is_detail, is_list, 51, 38, 535);
}

bool asst::OperBoxRecognitionTask::deep_scan()
{
    using namespace deep;

    m_own_opers.clear();
    m_details.clear();
    std::vector<std::string> last;
    auto stable_page = [&]() {
        cv::Mat previous;
        const cv::Rect band(28, 352, 1190, 22);
        for (int i = 0; i < 24 && !need_exit(); ++i) {
            const auto frame = ctrler()->get_image();
            const auto current = gray(frame);
            if (is_list(current)) {
                if (!previous.empty() && score(current, previous(band), band.x, band.y, 0) > 0.985) return frame;
                previous = current;
            }
            if (!sleep(160)) break;
        }
        return cv::Mat {};
    };
    // A sort change keeps the old scroll offset. Always rewind to a stationary first page.
    cv::Mat raw = stable_page();
    const cv::Rect strip(120, 352, 980, 22);
    for (int i = 0; i < 40; ++i) {
        const auto before = gray(raw);
        if (!is_list(before) || need_exit() ||
            !ctrler()->swipe(Point(140, 300), Point(1150, 300), 260) || !sleep(850)) return false;
        raw = stable_page();
        if (raw.empty()) return false;
        if (score(gray(raw), before(strip), strip.x, strip.y, 4) > 0.97) break;
        if (i == 39) return false;
    }
    int repeated = 0, realignments = 0;
    for (int page = 0; page < 200 && !need_exit(); ++page) {
        if (page != 0) raw = stable_page();
        const auto list = gray(raw);
        if (!is_list(list)) return false;
        OperBoxImageAnalyzer analyzer(raw);
        if (!analyzer.analyze()) return false;
        const auto& cards = analyzer.get_result();
        std::vector<std::string> current;
        for (const auto& box : cards) current.push_back(box.id);
        repeated = current == last ? repeated + 1 : 0;
        if (repeated >= 2) return !m_own_opers.empty();
        LogInfo << "DeepRecognition page" << page << cards.front().name << cards.back().name << m_own_opers.size();
        last = current;
        bool changed = false;
        for (const auto& box : cards) {
            if (box.id.empty()) continue;
            if (auto seen = m_own_opers.find(box.id); seen != m_own_opers.end()) {
                // Overlapping pages provide a second look at cards near an edge.
                if (seen->second.potential == 1 && box.potential > 1) seen->second.potential = box.potential;
                continue;
            }
            if (!(m_deep & (skills | modules))) {
                m_own_opers.emplace(box.id, box);
                continue;
            }
            const int x = box.rect.x, y = box.rect.y;
            if (x < 0 || x + 135 >= list.cols || y < 0 || y + 294 >= list.rows) return false;
            const cv::Rect name(x + 8, y + 267, 122, 24);
            // The header can already be visible while the cards are still fading in.
            // Discard stale coordinates and OCR this page again if it really shifted.
            auto matches = [&](const cv::Mat& screen) {
                return is_list(screen) && score(screen, list(name), name.x, name.y, 7) >= 0.78;
            };
            if (!matches(gray(ctrler()->get_image())) && !matches(gray(stable_page()))) {
                LogInfo << "DeepRecognition: reacquire page before reading" << box.name;
                changed = true;
                break;
            }
            if (need_exit() || !scan_detail(box)) return false;
            m_own_opers.emplace(box.id, box);
        }
        if (changed) {
            if (++realignments > 3 || need_exit()) return false;
            repeated = 0;
            last.clear();
            continue;
        }
        realignments = 0;
        callback_analyze_result(false);
        if (need_exit()) return false;
        if (!is_list(gray(ctrler()->get_image())) && stable_page().empty()) return false;
        if (!ctrler()->swipe(Point(906, 300), Point(548, 300), 720) || !sleep(920)) return false;
    }
    return false;
}

// This plugin imports the recognizer and the image type from the installed MAA
// distribution. No separate inference library, OCR weights, or capture handle.
#include <algorithm>
#include <cstring>
#include <memory>
#include <string>
#include <vector>
#include <fastdeploy/vision/ocr/ppocr/recognizer.h>

namespace {
using Reader = fastdeploy::vision::ocr::Recognizer;
struct Box { int x,y,w,h; };
constexpr int stride = 128;
}
#define API extern "C" __declspec(dllexport)
API void* OpenReader(const char* model, const char* keys) noexcept {
    if (!model || !keys) return nullptr;
    try {
        fastdeploy::RuntimeOption option;
        option.UseOrtBackend();
        option.UseCpu();
        option.SetCpuThreadNum(2);
        auto rec=std::make_unique<Reader>(model,"",keys,option,fastdeploy::ModelFormat::ONNX);
        if (!rec->Initialized()) return nullptr;
        return rec.release();
    } catch (...) { return nullptr; }
}
API void CloseReader(void* p) noexcept { delete static_cast<Reader*>(p); }
API int ReadShop(void* p, unsigned char* bgr, int length, const Box* boxes, int count,
                 char* output, int bytes, float* scores) noexcept {
    if(!p || !bgr || !output || !scores || !boxes || count<1 || count>40 ||
       length<1280*720*3 || bytes<count*stride) return 0;
    try {
        cv::Mat image(720,1280,CV_8UC3,bgr);
        std::vector<cv::Mat> images;
        for(int i=0;i<count;++i) {
            const auto& b=boxes[i];
            if(b.w<1 || b.h<1 || b.w>1280 || b.h>720 || b.x<0 || b.y<0 ||
               b.x>1280-b.w || b.y>720-b.h) return 0;
            images.push_back(image(cv::Rect(b.x,b.y,b.w,b.h)).clone());
        }
        std::vector<std::string> words;
        std::vector<float> confidence;
        if(!static_cast<Reader*>(p)->BatchPredict(images,&words,&confidence) ||
           words.size()!=count || confidence.size()!=count) return 0;
        for(int i=0;i<count;++i) {
            if(words[i].size()>=stride) return 0;
            std::memcpy(output+i*stride,words[i].c_str(),words[i].size()+1);
            scores[i]=confidence[i];
        }
        return 1;
    } catch(...) { return 0; }
}

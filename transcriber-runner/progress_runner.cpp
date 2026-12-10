#include "common-whisper.h"
#include "whisper.h"
#include <cstdio>
#include <chrono>
#include <climits>
#include <string>
#include <vector>

static void phase(const char * value) { std::printf("@phase:%s\n", value); std::fflush(stdout); }
static void progress(struct whisper_context *, struct whisper_state *, int value, void *) { std::printf("@progress:%d\n", value); std::fflush(stdout); }
static bool activity(void * data) {
    auto & last = *static_cast<std::chrono::steady_clock::time_point *>(data);
    auto now = std::chrono::steady_clock::now();
    if (now - last >= std::chrono::seconds(1)) {
        last = now;
        std::puts("@activity"); std::fflush(stdout);
    }
    return false;
}
static void segment(struct whisper_context * ctx, struct whisper_state *, int count, void *) {
    const int total = whisper_full_n_segments(ctx);
    for (int i = total - count; i < total; ++i) {
        const auto from = whisper_full_get_segment_t0(ctx, i); const auto to = whisper_full_get_segment_t1(ctx, i);
        std::string text = whisper_full_get_segment_text(ctx, i);
        for (auto & c : text) if (c == '\n' || c == '\r') c = ' ';
        std::printf("@segment:%lld:%lld:%s\n", (long long)from, (long long)to, text.c_str()); std::fflush(stdout);
    }
}
int main(int argc, char ** argv) {
    std::string model, audio, language = "es";
    for (int i = 1; i < argc; ++i) { std::string arg = argv[i]; if ((arg == "-m" || arg == "-f" || arg == "-l") && i + 1 < argc) { auto & target = arg == "-m" ? model : arg == "-f" ? audio : language; target = argv[++i]; } }
    if (model.empty() || audio.empty()) return 2;
    std::vector<float> pcm; std::vector<std::vector<float>> stereo;
    phase("audio");
    if (!read_audio_data(audio, pcm, stereo, false) || pcm.empty() || pcm.size() > INT_MAX) return 3;
    std::printf("@samples:%zu\n", pcm.size()); std::fflush(stdout);
    phase("model");
    auto params = whisper_context_default_params(); params.use_gpu = false; params.flash_attn = true;
    auto * ctx = whisper_init_from_file_with_params(model.c_str(), params); if (!ctx) return 4;
    auto full = whisper_full_default_params(WHISPER_SAMPLING_BEAM_SEARCH);
    full.language = language.c_str(); full.n_threads = 2;
    full.print_progress = false; full.print_realtime = false; full.print_timestamps = true;
    full.progress_callback = progress; full.new_segment_callback = segment;
    auto last = std::chrono::steady_clock::now();
    full.abort_callback = activity; full.abort_callback_user_data = &last;
    phase("inference");
    const int result = whisper_full(ctx, full, pcm.data(), (int)pcm.size()); whisper_free(ctx); return result == 0 ? 0 : 5;
}

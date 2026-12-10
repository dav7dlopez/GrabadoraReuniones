add_executable(meeting-transcriber progress_runner.cpp)
include(DefaultTargetOptions)
target_include_directories(meeting-transcriber PRIVATE ${CMAKE_CURRENT_SOURCE_DIR}/..)
target_link_libraries(meeting-transcriber PRIVATE common whisper ${FFMPEG_LIBRARIES} ${CMAKE_THREAD_LIBS_INIT})

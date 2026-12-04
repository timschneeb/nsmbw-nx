cmake_minimum_required(VERSION 3.25)

# Dawn's pinned macOS artifacts target 12.0. Set the same floor before project()
# initializes the Apple toolchain so direct developer CMake invocations cannot
# accidentally inherit the running SDK's deployment version. This cache entry
# is harmless on non-Apple platforms and remains overridable by a caller.
if(NOT CMAKE_OSX_DEPLOYMENT_TARGET)
    set(CMAKE_OSX_DEPLOYMENT_TARGET "12.0" CACHE STRING
        "Minimum macOS version supported by WiiCompiled" FORCE)
endif()
set_property(DIRECTORY APPEND PROPERTY CMAKE_CONFIGURE_DEPENDS
    "${CMAKE_CURRENT_SOURCE_DIR}/../VERSION")
project(mkw_recompiled)

if(CMAKE_SYSTEM_NAME STREQUAL "NintendoSwitch")
    # devkitA64 ships GCC, no Clang. See runtime/cmake/SwitchToolchain.cmake.
    if(NOT CMAKE_CXX_COMPILER_ID MATCHES "^(GNU|Clang)$" OR NOT CMAKE_SIZEOF_VOID_P EQUAL 8)
        message(FATAL_ERROR "WiiCompiled Switch builds require a 64-bit devkitA64 GCC toolchain")
    endif()
elseif(NOT CMAKE_CXX_COMPILER_ID MATCHES "^(Clang|AppleClang)$" OR NOT CMAKE_SIZEOF_VOID_P EQUAL 8)
    message(FATAL_ERROR "WiiCompiled requires a 64-bit Clang toolchain")
endif()

if(APPLE AND CMAKE_OSX_ARCHITECTURES)
    list(LENGTH CMAKE_OSX_ARCHITECTURES MKW_OSX_ARCHITECTURE_COUNT)
    if(MKW_OSX_ARCHITECTURE_COUNT GREATER 1)
        message(FATAL_ERROR
            "WiiCompiled supports one macOS architecture per build directory; "
            "configure separate arm64 and x86_64 build directories")
    endif()
    list(GET CMAKE_OSX_ARCHITECTURES 0 _mkw_osx_arch)
    set(CMAKE_SYSTEM_PROCESSOR "${_mkw_osx_arch}" CACHE STRING "Target processor architecture" FORCE)
    set(CMAKE_SYSTEM_PROCESSOR "${_mkw_osx_arch}")
endif()

if(WIN32 AND MINGW AND CMAKE_SYSTEM_PROCESSOR MATCHES "^(AMD64|amd64|x86_64|X86_64)$")
    set(MKW_PLATFORM_WINDOWS TRUE)
elseif(APPLE AND CMAKE_SYSTEM_PROCESSOR MATCHES "^(AMD64|amd64|x86_64|X86_64|arm64|ARM64)$")
    set(MKW_PLATFORM_MACOS TRUE)
    if(CMAKE_SYSTEM_PROCESSOR MATCHES "^(AMD64|amd64|x86_64|X86_64)$")
        set(MKW_PLATFORM_MACOS_X86_64 TRUE)
    else()
        set(MKW_PLATFORM_MACOS_ARM64 TRUE)
    endif()
elseif(ANDROID AND CMAKE_ANDROID_ARCH_ABI STREQUAL "arm64-v8a")
    # Cross-built with the NDK. The game is a shared library (libmain.so) that SDL's Android
    # activity loads; see cmake/PublicProducts.cmake.
    set(MKW_PLATFORM_ANDROID TRUE)
elseif(CMAKE_SYSTEM_NAME STREQUAL "NintendoSwitch" AND CMAKE_SYSTEM_PROCESSOR MATCHES "^(aarch64|AARCH64)$")
    # devkitA64 + libnx. Ships as a homebrew NRO, see cmake/PublicProducts.cmake.
    set(MKW_PLATFORM_SWITCH TRUE)
elseif(CMAKE_SYSTEM_NAME STREQUAL "Linux" AND CMAKE_SYSTEM_PROCESSOR MATCHES "^(AMD64|amd64|x86_64|X86_64|aarch64|arm64|ARM64)$")
    set(MKW_PLATFORM_LINUX TRUE)
else()
    message(FATAL_ERROR
        "WiiCompiled supports 64-bit LLVM-MinGW Clang on Windows, native Linux x86_64/aarch64, "
        "Apple Clang on macOS x86_64/arm64, the NDK for Android arm64-v8a, "
        "or devkitA64 for Nintendo Switch (via runtime/cmake/SwitchToolchain.cmake)")
endif()

if(NOT CMAKE_BUILD_TYPE STREQUAL "Release")
    message(FATAL_ERROR "WiiCompiled only supports Release builds")
endif()

option(MKW_BUILD_PRODUCTS "Build translated WiiCompiled product targets" ON)
option(MKW_BUILD_PSQ_TESTS "Build focused PSQ ISA tests" OFF)
option(MKW_ENABLE_SHADOW_SAMPLER "Instrument translated functions for the Switch shadow sampler" OFF)
option(MKW_ENABLE_HOST_SAMPLER "Enable the Switch host-PC sampler without instrumenting translated shards" OFF)
option(MKW_MEMTRACE "Trace heap allocations with the mem_tracker (Switch)" OFF)
# Two-pass profile-guided optimisation: "generate" records gcov counters on the console,
# "use" rebuilds against them. Empty is a normal build.
set(MKW_PGO "" CACHE STRING "Switch PGO pass: empty, generate or use")

# Preprocessor definitions that belong to this project's own code (the runtime,
# the translated shards and the product glue) and to nothing else. They are
# applied directory-scoped, immediately after the aurora add_subdirectory() call,
# so every target created afterwards (mkw_runtime_common, the translated shard
# libraries and the products in cmake/PublicProducts.cmake) inherits them while
# aurora-main and its third-party tree stay unaffected.
set(MKW_PROJECT_COMPILE_DEFINITIONS NOMINMAX)

set(CMAKE_CXX_STANDARD 17)

# Declared before the vendored libraries so the third-party block below can
# branch on it and so cmake/NativePrebuilt.cmake is included after the names it
# must provide are known.
set(MKW_NATIVE_PREBUILT_DIR "" CACHE PATH
    "Precompiled aurora/third-party package to link instead of building aurora-main")
# Maintainer-only counterpart: describe the configured aurora build so the
# package can be harvested from it.
set(MKW_NATIVE_PREBUILT_EXPORT_DIR "" CACHE PATH
    "Maintainer-only: write a description of the configured aurora build here")

# The two Crypto++ configuration macros are load-bearing for ABI: they shape the
# structs and inline code the headers generate, so a first-party TU including
# <cryptopp/...> must see exactly what the archive was compiled with. Both the
# from-source target below and the prebuilt import in cmake/NativePrebuilt.cmake
# consume this one definition.
set(MKW_CRYPTOPP_INTERFACE_DEFINITIONS CRYPTOPP_DISABLE_ASM CRYPTOPP_NO_GLOBAL_BYTE)

# Riivolution XML is parsed with pugixml, matching the parser used by Dolphin.
# The four upstream files from v1.15 (ee86beb30e4973f5feffe3ce63bfa4fbadf72f38)
# are vendored so builds remain usable with FETCHCONTENT_FULLY_DISCONNECTED.
add_library(mkw_pugixml STATIC third_party/pugixml/pugixml.cpp)
add_library(mkw::pugixml ALIAS mkw_pugixml)
target_include_directories(mkw_pugixml PUBLIC third_party/pugixml)
target_compile_features(mkw_pugixml PUBLIC cxx_std_17)
set_target_properties(mkw_pugixml PROPERTIES UNITY_BUILD OFF)

# The HD Texture Pack (src/hd_texture_pack.cpp) comes as a .7z: the LZMA SDK's public-domain C 7z
# decoder, only its LZMA / LZMA2 path (third_party/lzma-sdk/README.md), compiled locally like pugixml.
add_library(mkw_lzma STATIC
    third_party/lzma-sdk/7zArcIn.c third_party/lzma-sdk/7zBuf.c third_party/lzma-sdk/7zCrc.c third_party/lzma-sdk/Bcj2.c
    third_party/lzma-sdk/7zCrcOpt.c third_party/lzma-sdk/7zDec.c third_party/lzma-sdk/7zStream.c
    third_party/lzma-sdk/CpuArch.c third_party/lzma-sdk/LzmaDec.c third_party/lzma-sdk/Lzma2Dec.c)
add_library(mkw::lzma ALIAS mkw_lzma)
target_include_directories(mkw_lzma PUBLIC third_party/lzma-sdk)
target_compile_definitions(mkw_lzma PRIVATE Z7_NO_METHODS_FILTERS)
target_compile_options(mkw_lzma PRIVATE -w)
set_target_properties(mkw_lzma PROPERTIES UNITY_BUILD OFF)

# POSIX x86-64 guest-fiber scheduling (runtime/src/host_context.cpp) needs a symmetric
# stackful-coroutine primitive to stand in for Win32 Fibers. libco's co_switch() transfers
# directly to any other created coroutine, matching SwitchToFiber's semantics exactly (unlike
# asymmetric resume/yield coroutine libraries, which would need every call site restructured).
# Vendored from upstream (higan-emu/libco @ e18e09d, 2019-10-16, ISC license; valgrind.h is
# separately BSD-style licensed, see third_party/libco/LICENSE). Windows keeps native Fibers;
# Apple Silicon uses the project's x18-safe AArch64 assembly backend, while Intel macOS uses
# libco's existing System V AMD64 backend.
if(MKW_PLATFORM_LINUX OR MKW_PLATFORM_MACOS_X86_64)
    add_library(mkw_libco STATIC third_party/libco/libco.c)
    add_library(mkw::libco ALIAS mkw_libco)
    target_include_directories(mkw_libco PUBLIC third_party/libco)
    set_target_properties(mkw_libco PROPERTIES UNITY_BUILD OFF)
endif()

# Runtime configuration is real TOML, parsed by toml11 rather than a project-
# specific line parser. Keep it header-only and vendored so disconnected release
# builds have exactly the same parser as developer builds.
add_library(mkw_toml11 INTERFACE)
add_library(mkw::toml11 ALIAS mkw_toml11)
target_include_directories(mkw_toml11 SYSTEM INTERFACE third_party/toml11)
target_compile_features(mkw_toml11 INTERFACE cxx_std_17)

# Wii ES signatures use the standard binary-field sect233r1 curve. Crypto++
# supplies that curve, SHA-1, ECDSA and an OS-seeded CSPRNG. The complete 8.9.0
# source distribution is vendored. Assembly and algorithm-specific SIMD units
# are disabled to keep the library portable and independent of the runtime's
# x86-64-v3 policy; the static linker retains only the algorithms we reference.
#
# Crypto++ is by far the most expensive vendored library to compile (~150
# translation units), and under the shipped fixed toolchain it is bit-for-bit
# identical for every user, so the prebuilt package harvests its archive and
# this block is skipped entirely in that mode (see cmake/NativePrebuilt.cmake).
if(NOT MKW_NATIVE_PREBUILT_DIR)
    file(GLOB MKW_CRYPTOPP_SOURCES CONFIGURE_DEPENDS
        "${CMAKE_CURRENT_LIST_DIR}/third_party/cryptopp/*.cpp")
    list(FILTER MKW_CRYPTOPP_SOURCES EXCLUDE REGEX
        "/(adhoc|bench[123]|datatest|dlltest|fipsalgt|fipstest|pch|regtest[1234]|simple|test|validat[0-9]+)\\.cpp$")
    list(FILTER MKW_CRYPTOPP_SOURCES EXCLUDE REGEX
        "(_avx|_ppc|_simd|_sse)\\.cpp$")
    add_library(mkw_cryptopp STATIC ${MKW_CRYPTOPP_SOURCES})
    add_library(mkw::cryptopp ALIAS mkw_cryptopp)
    target_include_directories(mkw_cryptopp SYSTEM PUBLIC third_party)
    target_compile_features(mkw_cryptopp PUBLIC cxx_std_17)
    target_compile_definitions(mkw_cryptopp PUBLIC ${MKW_CRYPTOPP_INTERFACE_DEFINITIONS})
    target_compile_options(mkw_cryptopp PRIVATE -w)
    set_target_properties(mkw_cryptopp PROPERTIES UNITY_BUILD OFF)
    if(MKW_PLATFORM_SWITCH)
        # The disc reader decrypts every 2 MiB window with AES-CBC, and the table-based block
        # function is the slowest part of a load. The Switch toolchain already compiles with
        # armv8-a+crypto, so only the SIMD unit that CRYPTOPP_DISABLE_ASM keeps out is missing;
        # adding it makes the ARMv8 AES block functions available to the same dispatcher.
        target_sources(mkw_cryptopp PRIVATE
            "${CMAKE_CURRENT_LIST_DIR}/third_party/cryptopp/rijndael_simd.cpp")
        target_compile_definitions(mkw_cryptopp PUBLIC CRYPTOPP_ARM_AES_AVAILABLE=1)
        # adv_simd.h's NEON helpers are gated on the ISA macros the disable keeps off, so they are
        # turned on for this unit only (the rest of the library stays C++-only).
        set_source_files_properties("${CMAKE_CURRENT_LIST_DIR}/third_party/cryptopp/rijndael_simd.cpp"
            PROPERTIES COMPILE_DEFINITIONS "CRYPTOPP_ARM_NEON_AVAILABLE=1;CRYPTOPP_ARM_NEON_HEADER=1")
    endif()
    if(MKW_PLATFORM_ANDROID)
        # On Android Crypto++ asks the NDK's cpufeatures helper which ARM extensions exist.
        set(MKW_NDK_CPUFEATURES_DIR "${ANDROID_NDK}/sources/android/cpufeatures")
        target_sources(mkw_cryptopp PRIVATE "${MKW_NDK_CPUFEATURES_DIR}/cpu-features.c")
        target_include_directories(mkw_cryptopp PRIVATE "${MKW_NDK_CPUFEATURES_DIR}")
    endif()
endif()

# TLS for non-Windows guest network HLE (runtime/src/hle/net/network_ssl.cpp) - the Windows path
# uses Schannel (a Windows-only OS API), which has no equivalent on Linux/Android, so this project
# needs its own TLS library there. mbed TLS was chosen over OpenSSL specifically because it cross-
# compiles cleanly for Android with nothing beyond a plain C toolchain (no perl/asm build-script
# dependency the way OpenSSL's build has), matching how this project already prefers toolchain-
# simple libraries (see Crypto++ above, similarly stripped of ASM/SIMD for portability).
# The from-source build fetches a pinned upstream tarball with a checked SHA-256.
# The Linux native prebuilt package instead ships its compiled archives and headers.
# Bump both values in cmake/MbedTLSPin.cmake when updating; the hash comes from
# upstream's signed `mbedtls-<version>-sha256sum.txt` release asset.
#
# The alias exists on every platform so the link lines in cmake/PublicProducts.cmake stay
# platform-independent, but it is only populated where network_ssl.cpp actually compiles the mbed
# TLS path (`#ifndef _WIN32`). Windows keeps Schannel and must not fetch anything: its builds run
# with FETCHCONTENT_FULLY_DISCONNECTED=ON against the offline dependency set prepared by
# Launcher/Prepare-Dependencies.ps1, so an unconditional fetch would fail a clean configure there
# and would also add a dependency Windows never links.
add_library(mkw_mbedtls INTERFACE)
add_library(mkw::mbedtls ALIAS mkw_mbedtls)
if(NOT MKW_PLATFORM_WINDOWS)
    include("${CMAKE_CURRENT_LIST_DIR}/cmake/MbedTLSPin.cmake")
    if(NOT MKW_NATIVE_PREBUILT_DIR)
        include(FetchContent)
        FetchContent_Declare(mkw_mbedtls_upstream
            URL "https://github.com/Mbed-TLS/mbedtls/releases/download/mbedtls-${MKW_MBEDTLS_VERSION}/mbedtls-${MKW_MBEDTLS_VERSION}.tar.bz2"
            URL_HASH SHA256=${MKW_MBEDTLS_SHA256}
            DOWNLOAD_EXTRACT_TIMESTAMP FALSE
        )
        # Subproject mode already disables testing and codegen; it still enables programs.
        set(ENABLE_PROGRAMS OFF CACHE BOOL "" FORCE)
        set(ENABLE_TESTING OFF CACHE BOOL "" FORCE)
        set(MBEDTLS_FATAL_WARNINGS OFF CACHE BOOL "" FORCE)
        set(DISABLE_PACKAGE_CONFIG_AND_INSTALL ON CACHE BOOL "" FORCE)
        FetchContent_MakeAvailable(mkw_mbedtls_upstream)
        target_link_libraries(mkw_mbedtls INTERFACE MbedTLS::mbedtls MbedTLS::mbedx509 MbedTLS::mbedcrypto)
        if(MKW_PLATFORM_SWITCH)
            # Horizon has no Unix/Windows entropy source. Entropy comes from
            # libnx randomGet, see src/platform/switch/mbedtls_hardware_poll.cpp.
            foreach(_mkw_mbedtls_target mbedcrypto mbedx509 mbedtls)
                if(TARGET ${_mkw_mbedtls_target})
                    target_compile_definitions(${_mkw_mbedtls_target} PUBLIC
                        MBEDTLS_NO_PLATFORM_ENTROPY MBEDTLS_ENTROPY_HARDWARE_ALT
                        MBEDTLS_PLATFORM_MS_TIME_ALT MBEDTLS_TIMING_ALT
                        MBEDTLS_PLATFORM_IS_UNIXLIKE)
                    # Serves "timing_alt.h" for MBEDTLS_TIMING_ALT.
                    target_include_directories(${_mkw_mbedtls_target} PUBLIC
                        "${CMAKE_CURRENT_LIST_DIR}/src/platform/switch")
                endif()
            endforeach()
        endif()
    endif()
endif()

set(MKW_TRANSLATED_COMPILE_JOBS 0 CACHE STRING
    "Cap on concurrently compiling translated shard TUs via a Ninja job pool (0 = uncapped). \
Scheduling only - never affects output bytes, so it is deliberately outside the canonical flag fingerprint.")
set(MKW_CPPWINRT_INCLUDE_DIR "" CACHE PATH "Optional self-contained C++/WinRT include directory")

# Precompiled aurora + third-party package (see launcher/Prepare-NativePrebuilt.ps1).
# Empty - the default - keeps the from-source behaviour every developer build
# uses. When set, aurora-main, its extern/ tree and the vendored Crypto++ are
# not compiled at all; imported targets with the same names are wired up from
# the package instead, so this project's own code compiles and links exactly
# as before.
set(MKW_AURORA_DIR "${CMAKE_CURRENT_LIST_DIR}/../aurora-main")

# The translator's explicit float casts are PPC single-precision rounding points.
# Fast-math may erase them and change guest-visible integer conversions.
set(MKW_TRANSLATED_PPC_FP_OPTIONS -fno-fast-math -ffp-contract=off)

# kpad.cpp derives the accelerometer values the game reads (magnitude, speed, acc_vertical) in
# native float math; network play needs them bit-identical on x86 and ARM, as the translated
# code is. nsmbw_camera.cpp stands in for translated camera-limit functions, so the same holds.
set(MKW_PPC_SEMANTIC_RUNTIME_SOURCES
    "${CMAKE_CURRENT_LIST_DIR}/src/ppc_helpers.cpp"
    "${CMAKE_CURRENT_LIST_DIR}/src/fpu_helpers.cpp"
    "${CMAKE_CURRENT_LIST_DIR}/src/ppc_quantized.cpp"
    "${CMAKE_CURRENT_LIST_DIR}/src/hle/input/kpad.cpp"
    "${CMAKE_CURRENT_LIST_DIR}/src/hle/nsmbw_camera.cpp"
    "${CMAKE_CURRENT_LIST_DIR}/src/hle/nsmbw_water_hle.cpp")
set_source_files_properties(${MKW_PPC_SEMANTIC_RUNTIME_SOURCES} PROPERTIES
    SKIP_UNITY_BUILD_INCLUSION ON
    SKIP_PRECOMPILE_HEADERS ON
    COMPILE_OPTIONS "${MKW_TRANSLATED_PPC_FP_OPTIONS}")
# dlmalloc defines its own allocator macros and globals; keep it in its own TU.
set_source_files_properties("${CMAKE_CURRENT_LIST_DIR}/src/platform/switch/malloc_dl.cpp"
    PROPERTIES SKIP_UNITY_BUILD_INCLUSION ON)
# The NSMBW sampling profiler includes <windows.h>; keep it out of the unity batches.
set_source_files_properties("${CMAKE_CURRENT_LIST_DIR}/src/guest_profiler.cpp" PROPERTIES SKIP_UNITY_BUILD_INCLUSION ON)
# The Switch shadow sampler defines the instrumentation callbacks directly.
set_source_files_properties("${CMAKE_CURRENT_LIST_DIR}/src/shadow_sampler.cpp" PROPERTIES SKIP_UNITY_BUILD_INCLUSION ON)
# The game picker includes <windows.h> and the shell's headers (Windows), or Dear ImGui's SDL backends
# (Linux); keep each out of the unity batches too.
set_source_files_properties(
    "${CMAKE_CURRENT_LIST_DIR}/src/game_picker_win32.cpp"
    "${CMAKE_CURRENT_LIST_DIR}/src/game_picker_sdl.cpp"
    PROPERTIES SKIP_UNITY_BUILD_INCLUSION ON)
# Match the optimization policy of the translated callers as well as their FP policy.
# The SLP flag is spelled per compiler (Clang accepts only its own).
set_property(SOURCE "${CMAKE_CURRENT_LIST_DIR}/src/ppc_quantized.cpp" APPEND PROPERTY
    COMPILE_OPTIONS -O2 $<$<CXX_COMPILER_ID:Clang>:-fno-slp-vectorize>
    $<$<CXX_COMPILER_ID:GNU>:-fno-tree-slp-vectorize>)

# ----------------------------------------------------------------------
# Third-party: aurora-main (provides SDL3 + GPU backends)
# ----------------------------------------------------------------------
if(MKW_NATIVE_PREBUILT_DIR)
    # Precompiled aurora + third-party archives. The source trees are still
    # present (the runtime includes aurora headers directly), they are simply
    # not compiled here.
    include("${CMAKE_CURRENT_LIST_DIR}/cmake/NativePrebuilt.cmake")
else()
    if(NOT EXISTS ${MKW_AURORA_DIR}/CMakeLists.txt)
        message(FATAL_ERROR "Requested aurora-main but ${MKW_AURORA_DIR} is missing")
    endif()
    set(DAWN_ENABLE_D3D11 OFF CACHE BOOL "" FORCE)
    if(MKW_PLATFORM_WINDOWS)
        set(DAWN_ENABLE_D3D12 ON CACHE BOOL "" FORCE)
        set(DAWN_ENABLE_VULKAN ON CACHE BOOL "" FORCE)
        set(DAWN_ENABLE_METAL OFF CACHE BOOL "" FORCE)
        set(TINT_BUILD_HLSL_WRITER ON CACHE BOOL "" FORCE)
    elseif(MKW_PLATFORM_MACOS)
        set(DAWN_ENABLE_D3D12 OFF CACHE BOOL "" FORCE)
        set(DAWN_ENABLE_VULKAN OFF CACHE BOOL "" FORCE)
        set(DAWN_ENABLE_METAL ON CACHE BOOL "" FORCE)
        set(TINT_BUILD_HLSL_WRITER OFF CACHE BOOL "" FORCE)
    else()
        set(DAWN_ENABLE_D3D12 OFF CACHE BOOL "" FORCE)
        set(DAWN_ENABLE_VULKAN ON CACHE BOOL "" FORCE)
        set(DAWN_ENABLE_METAL OFF CACHE BOOL "" FORCE)
        set(TINT_BUILD_HLSL_WRITER OFF CACHE BOOL "" FORCE)
    endif()
    set(DAWN_BUILD_SAMPLES OFF CACHE BOOL "" FORCE)
    set(DAWN_BUILD_TESTS OFF CACHE BOOL "" FORCE)

    # Provide a tiny stub for DXProgrammableCapture when the SDK/PIX headers are
    # missing (common on MinGW). Dawn only includes the header; no symbols are
    # referenced when PIX isn't present.
    if(MKW_PLATFORM_WINDOWS)
        set(MKW_DX_STUB_DIR "${CMAKE_BINARY_DIR}/aurora_dx_stubs")
        if(NOT EXISTS "${MKW_DX_STUB_DIR}/DXProgrammableCapture.h")
            file(MAKE_DIRECTORY ${MKW_DX_STUB_DIR})
            file(WRITE "${MKW_DX_STUB_DIR}/DXProgrammableCapture.h"
"#pragma once\n// Stubbed PIX capture header for Dawn; no functionality when PIX isn't present.\n")
        endif()
    endif()
    # Deliberately NOT injected project-wide. Only a from-source Dawn build ever
    # includes DXProgrammableCapture.h, and this tree consumes Dawn as a prebuilt
    # package (AURORA_DAWN_PROVIDER=package), so the old
    # include_directories()/add_compile_options(-I...) pair only added a dead
    # -I to every one of the ~500 third-party and runtime compile lines. The
    # aurora_* targets that do want it get it from the
    # target_include_directories() call further down; a from-source Dawn build
    # should add it to the Dawn targets the same way.

    # Keep SDL3 lean when aurora is enabled.
    set(SDL_SHARED OFF CACHE BOOL "" FORCE)
    set(SDL_STATIC ON CACHE BOOL "" FORCE)
    set(SDL_TEST OFF CACHE BOOL "" FORCE)

    if(MKW_PLATFORM_SWITCH)
        # The default vendor archive is a dawn-build tag absent upstream
        # (google/dawn returns 404). Use the encounter fork tarball from the
        # Dusklight Switch port instead. Non-Switch builds keep the default.
        set(AURORA_DAWN_VENDOR_URL
            "https://github.com/encounter/dawn/archive/1155e0ed531126f33a1279afa029349651ca1c93.tar.gz"
            CACHE STRING "Dawn vendor source archive URL")
    endif()

    # MinGW/WSL can choke on SDL precompiled headers; disable PCH for aurora/SDL.
    set(CMAKE_DISABLE_PRECOMPILE_HEADERS ON)
    # Isolate aurora build products to a subdirectory under the main build dir.
    add_subdirectory(${MKW_AURORA_DIR} ${CMAKE_BINARY_DIR}/aurora-build EXCLUDE_FROM_ALL)
    set(CMAKE_DISABLE_PRECOMPILE_HEADERS OFF)

    if(MKW_PLATFORM_SWITCH)
        # Horizon has no libdl, but vendor targets unconditionally carry
        # ${CMAKE_DL_LIBS}. Strip it at product layer; vendor stays untouched.
        foreach(t TracyClient dawn::webgpu_dawn dawn_native dawn_common)
            if(TARGET ${t})
                set(_mkw_target ${t})
                get_target_property(_mkw_alias ${t} ALIASED_TARGET)
                if(_mkw_alias)
                    set(_mkw_target ${_mkw_alias})
                endif()
                get_target_property(_mkw_dl_libs ${_mkw_target} INTERFACE_LINK_LIBRARIES)
                if(_mkw_dl_libs)
                    # Dawn's installed config wraps it as $<LINK_ONLY:dl>.
                    list(REMOVE_ITEM _mkw_dl_libs dl -ldl "$<LINK_ONLY:dl>")
                    set_target_properties(${_mkw_target} PROPERTIES INTERFACE_LINK_LIBRARIES "${_mkw_dl_libs}")
                endif()
            endif()
        endforeach()
        # Portlibs freetype (found system-wide by aurora, PRIVATE to imgui)
        # needs harfbuzz+bz2, and harfbuzz refers back to freetype. Appending
        # the group to Freetype::Freetype itself puts it adjacent to every
        # freetype reference on the one-pass link line, wherever BFS order
        # lands it; a trailing group at the exe cannot cover a late ref.
        if(TARGET Freetype::Freetype)
            target_link_libraries(Freetype::Freetype INTERFACE
                "-Wl,--start-group"
                "$ENV{DEVKITPRO}/portlibs/switch/lib/libharfbuzz.a"
                "$ENV{DEVKITPRO}/portlibs/switch/lib/libbz2.a"
                "-Wl,--end-group")
        endif()
    endif()

    # Keep upstream Aurora split: several sources intentionally use file-local
    # names that collide under this repo's aggressive unity build settings.
    set(AURORA_TARGETS aurora_core aurora_gx aurora_pad aurora_si aurora_mtx aurora_vi)
    foreach(t ${AURORA_TARGETS})
        if(TARGET ${t})
            set_target_properties(${t} PROPERTIES UNITY_BUILD OFF)
            target_compile_options(${t} PRIVATE -O3 -ffast-math -w -pipe)
            if(MKW_PLATFORM_WINDOWS)
                target_include_directories(${t} PRIVATE ${MKW_DX_STUB_DIR})
            endif()
            # Aurora's own sources include Windows headers and call std::min/max;
            # they relied on the old project-wide NOMINMAX that no longer leaks
            # into this subtree, so the define is applied per target here.
            target_compile_definitions(${t} PRIVATE NOMINMAX)
        endif()
    endforeach()

    # Frame interpolation filters guest NaN/Inf matrices out of a std::sort
    # comparator, which makes its std::isfinite guards load-bearing for memory
    # safety, not just match quality. -ffinite-math-only (part of -ffast-math
    # above) folds those guards to constants and poisons NaN float arguments
    # via nofpclass, so this one file opts back out of the finite-math
    # assumption; the file #errors if built without this. Source-scoped
    # COMPILE_OPTIONS append after the target options, so this overrides the
    # target's -ffast-math for exactly this TU.
    if(TARGET aurora_gx)
        set_source_files_properties("${MKW_AURORA_DIR}/lib/gx/frame_interpolation.cpp"
            TARGET_DIRECTORY aurora_gx
            PROPERTIES COMPILE_OPTIONS "-fno-finite-math-only")
    endif()

    if(MKW_NATIVE_PREBUILT_EXPORT_DIR)
        include("${CMAKE_CURRENT_LIST_DIR}/cmake/NativePrebuiltExport.cmake")
    endif()
endif()

# Everything from here down is this project's own code, so this is where the
# project definitions enter the directory scope. A directory-scoped definition
# seeds the COMPILE_DEFINITIONS of targets as they are created, which means:
#   * aurora-main and its third-party tree were added above -> unaffected;
#   * mkw_runtime_common, the translated shard libraries and the products in
#     cmake/PublicProducts.cmake are all created below (that file is include()d,
#     not add_subdirectory()d, so it shares this directory scope) -> they pick
#     the definitions up exactly as before.
if(MKW_PROJECT_COMPILE_DEFINITIONS)
    add_compile_definitions(${MKW_PROJECT_COMPILE_DEFINITIONS})
endif()

# Bluetooth passthrough's libusb (Windows: aurora's; Linux: built here; elsewhere none).
include("${CMAKE_CURRENT_LIST_DIR}/cmake/BtPassthrough.cmake")

# Runtime sources. CONFIGURE_DEPENDS costs one glob re-check per build (measured
# at ~55 ms across the 100+ globs this build already re-verifies for SDL), and it
# buys correctness: without it, a newly added src/*.cpp that is not referenced by
# a registration file is silently never compiled and never errors. The stale-glob
# failure mode is worth far more than the milliseconds.
file(GLOB_RECURSE SOURCES CONFIGURE_DEPENDS "src/*.cpp")

# The disc ID the game folder must carry: the translated code is baked in, so a build made from a
# mod's patched code (projects/nsmbw/recomp-newer.yml, Newer is SMNE03) accepts that mod's disc;
# src/product/base_product.cpp names the game and the disc it needs from it.
set(NSMBW_GAME_ID "SMNE01" CACHE STRING "Disc ID (boot.bin) of the game this build was translated for")
# Product identity for src/product/base_product.cpp: vanilla or a mod product. Empty keeps the
# historical mapping from the disc ID, so existing Newer build directories still work.
set(NSMBW_PRODUCT "" CACHE STRING "Product identity (vanilla, newer, holiday, fallingleaf, another, summersun); derived from NSMBW_GAME_ID when empty")
if(NSMBW_PRODUCT STREQUAL "")
    if(NSMBW_GAME_ID STREQUAL "SMNE03")
        set(NSMBW_PRODUCT "newer")
    else()
        set(NSMBW_PRODUCT "vanilla")
    endif()
endif()
set_source_files_properties("${CMAKE_CURRENT_LIST_DIR}/src/product/base_product.cpp" PROPERTIES
    COMPILE_DEFINITIONS "NSMBW_GAME_ID=\"${NSMBW_GAME_ID}\";NSMBW_PRODUCT=\"${NSMBW_PRODUCT}\"")
# The water HLE is registered by address and replaces the translated dispatcher. Both generated
# trees skip 0x8000D000, so the native dispatcher is the only definition.
if(MKW_PLATFORM_MACOS)
    list(REMOVE_ITEM SOURCES "${CMAKE_CURRENT_LIST_DIR}/src/guest_flat_memory.cpp")
    if(MKW_PLATFORM_MACOS_ARM64)
        # HostContext's Apple Silicon backend is implemented in a small assembly
        # companion. It must be part of the product runtime as well as the
        # standalone context test; otherwise the final executable is missing
        # mkw_co_init/mkw_co_switch at link time.
        enable_language(ASM)
        list(APPEND SOURCES "${CMAKE_CURRENT_LIST_DIR}/src/platform/macos/co_switch.S")
    endif()
else()
    list(REMOVE_ITEM SOURCES "${CMAKE_CURRENT_LIST_DIR}/src/guest_flat_memory_macos.cpp")
    if(MKW_PLATFORM_SWITCH)
        list(REMOVE_ITEM SOURCES "${CMAKE_CURRENT_LIST_DIR}/src/guest_flat_memory.cpp")
    else()
        list(REMOVE_ITEM SOURCES "${CMAKE_CURRENT_LIST_DIR}/src/guest_flat_memory_switch.cpp")
    endif()
    if(NOT MKW_PLATFORM_SWITCH)
        list(REMOVE_ITEM SOURCES "${CMAKE_CURRENT_LIST_DIR}/src/platform/switch/mbedtls_hardware_poll.cpp")
        list(REMOVE_ITEM SOURCES "${CMAKE_CURRENT_LIST_DIR}/src/platform/switch/posix_stubs.cpp")
        list(REMOVE_ITEM SOURCES "${CMAKE_CURRENT_LIST_DIR}/src/platform/switch/egl_stubs.cpp")
        list(REMOVE_ITEM SOURCES "${CMAKE_CURRENT_LIST_DIR}/src/platform/switch/libnx_shims.cpp")
        list(REMOVE_ITEM SOURCES "${CMAKE_CURRENT_LIST_DIR}/src/platform/switch/fastmem_fault.cpp")
        list(REMOVE_ITEM SOURCES "${CMAKE_CURRENT_LIST_DIR}/src/platform/switch/malloc_dl.cpp")
        list(REMOVE_ITEM SOURCES "${CMAKE_CURRENT_LIST_DIR}/src/platform/switch/boot_splash.cpp")
        list(REMOVE_ITEM SOURCES "${CMAKE_CURRENT_LIST_DIR}/src/platform/switch/aurora_hooks.cpp")
        list(REMOVE_ITEM SOURCES "${CMAKE_CURRENT_LIST_DIR}/src/platform/switch/touch_input.cpp")
    endif()
    if(MKW_PLATFORM_ANDROID)
        # Android shares HostContext's AArch64 assembly backend with Apple Silicon, in its ELF
        # spelling (and without touching x18, the thread's shadow-call-stack register).
        enable_language(ASM)
        list(APPEND SOURCES "${CMAKE_CURRENT_LIST_DIR}/src/platform/android/co_switch.S")
    endif()
    if(MKW_PLATFORM_SWITCH)
        # Same AArch64 ELF switcher: leaf-only, same frame layout, x18 untouched.
        enable_language(ASM)
        list(APPEND SOURCES "${CMAKE_CURRENT_LIST_DIR}/src/platform/android/co_switch.S")
        # Strong __libnx_exception_entry for fault-driven guest MMIO loads.
        list(APPEND SOURCES "${CMAKE_CURRENT_LIST_DIR}/src/platform/switch/fastmem_entry.S")
        # Boot splash logo, embedded as PNG and decoded at startup. The assembler reads it from
        # the build root. Mod builds use their own banner.
        if(NSMBW_PRODUCT STREQUAL "newer")
            set(MKW_SWITCH_BOOT_LOGO
                "${CMAKE_CURRENT_LIST_DIR}/src/platform/switch/newersmbw_logo.png")
        elseif(NSMBW_PRODUCT STREQUAL "holiday")
            set(MKW_SWITCH_BOOT_LOGO
                "${CMAKE_CURRENT_LIST_DIR}/src/platform/switch/newersmbw-holiday_logo.png")
        elseif(NSMBW_PRODUCT STREQUAL "fallingleaf")
            set(MKW_SWITCH_BOOT_LOGO
                "${CMAKE_CURRENT_LIST_DIR}/src/platform/switch/newersmbw-fallingleaf_logo.png")
        elseif(NSMBW_PRODUCT STREQUAL "another")
            set(MKW_SWITCH_BOOT_LOGO
                "${CMAKE_CURRENT_LIST_DIR}/src/platform/switch/another_logo.png")
        elseif(NSMBW_PRODUCT STREQUAL "summersun")
            set(MKW_SWITCH_BOOT_LOGO
                "${CMAKE_CURRENT_LIST_DIR}/src/platform/switch/newersmbw-summersun_logo.png")
        else()
            set(MKW_SWITCH_BOOT_LOGO
                "${CMAKE_CURRENT_LIST_DIR}/src/platform/switch/nsmbw_logo.png")
        endif()
        configure_file("${MKW_SWITCH_BOOT_LOGO}" "${CMAKE_CURRENT_BINARY_DIR}/boot_logo.png" COPYONLY)
        list(APPEND SOURCES "${CMAKE_CURRENT_LIST_DIR}/src/platform/switch/boot_logo.S")
        # boot_logo.S .incbin's the build-root PNG, which the assembler dependency scanner cannot see.
        set_source_files_properties(
            "${CMAKE_CURRENT_LIST_DIR}/src/platform/switch/boot_logo.S"
            PROPERTIES OBJECT_DEPENDS "${CMAKE_CURRENT_BINARY_DIR}/boot_logo.png")

    endif()
endif()
set(MKW_PLATFORM_SOURCE "${CMAKE_CURRENT_LIST_DIR}/src/platform/host_platform.cpp")
set(MKW_BASE_PRODUCT_SOURCE "${CMAKE_CURRENT_LIST_DIR}/src/product/base_product.cpp")
set(MKW_RETRO_REWIND_PRODUCT_SOURCE "${CMAKE_CURRENT_LIST_DIR}/src/product/retro_rewind_product.cpp")
# The host ISA guard is the one translation unit that must not receive the
# x86-64-v3 flags, so it gets its own object library instead of riding along in
# mkw_runtime_common. See cmake/PublicProducts.cmake and the file's own header.
set(MKW_CPU_BASELINE_SOURCE "${CMAKE_CURRENT_LIST_DIR}/src/host_cpu_baseline.cpp")
list(REMOVE_ITEM SOURCES ${MKW_BASE_PRODUCT_SOURCE} ${MKW_RETRO_REWIND_PRODUCT_SOURCE}
     ${MKW_CPU_BASELINE_SOURCE} ${MKW_PLATFORM_SOURCE})

# This deliberately small library contains host services that are safe to
# validate before guest memory and fiber work makes a full runtime build viable.
add_library(mkw_platform STATIC "${MKW_PLATFORM_SOURCE}")
target_include_directories(mkw_platform PUBLIC "${CMAKE_CURRENT_LIST_DIR}/include")
target_compile_features(mkw_platform PUBLIC cxx_std_17)
set_target_properties(mkw_platform PROPERTIES UNITY_BUILD OFF)

# Keep these independent from Aurora's BUILD_TESTING option: they validate the
# project's host-platform contracts, not Aurora's third-party test suite.
enable_testing()
if(MKW_BUILD_PSQ_TESTS)
    add_executable(mkw_psq_helpers_tests
        "${CMAKE_CURRENT_LIST_DIR}/tests/psq_helpers_tests.cpp"
        "${CMAKE_CURRENT_LIST_DIR}/src/ppc_quantized.cpp")
    target_include_directories(mkw_psq_helpers_tests PRIVATE
        "${CMAKE_CURRENT_LIST_DIR}/tests/psq_memory"
        "${CMAKE_CURRENT_LIST_DIR}/include/isa"
        "${CMAKE_CURRENT_LIST_DIR}/include")
    target_compile_features(mkw_psq_helpers_tests PRIVATE cxx_std_17)
    target_compile_options(mkw_psq_helpers_tests PRIVATE
        -O2 ${MKW_TRANSLATED_PPC_FP_OPTIONS}
        $<$<CXX_COMPILER_ID:Clang>:-fno-slp-vectorize>
        $<$<CXX_COMPILER_ID:GNU>:-fno-tree-slp-vectorize>)
    if(CMAKE_SYSTEM_PROCESSOR MATCHES "^(AMD64|amd64|x86_64|X86_64)$")
        target_compile_options(mkw_psq_helpers_tests PRIVATE -march=x86-64-v3)
    endif()
    set_target_properties(mkw_psq_helpers_tests PROPERTIES UNITY_BUILD OFF)
    add_test(NAME mkw_psq_helpers_tests COMMAND mkw_psq_helpers_tests)
    add_test(NAME mkw_psq_reserved_tests COMMAND "${CMAKE_COMMAND}"
        "-DPSQ_TEST_EXECUTABLE=$<TARGET_FILE:mkw_psq_helpers_tests>"
        -P "${CMAKE_CURRENT_LIST_DIR}/tests/psq_reserved_tests.cmake")
endif()

add_executable(mkw_platform_paths_tests "${CMAKE_CURRENT_LIST_DIR}/tests/platform_paths_tests.cpp")
target_link_libraries(mkw_platform_paths_tests PRIVATE mkw_platform)
target_compile_features(mkw_platform_paths_tests PRIVATE cxx_std_17)
add_test(NAME mkw_platform_paths_tests COMMAND mkw_platform_paths_tests)

add_executable(mkw_runtime_config_tests "${CMAKE_CURRENT_LIST_DIR}/tests/runtime_config_tests.cpp")
target_include_directories(mkw_runtime_config_tests PRIVATE
    "${CMAKE_CURRENT_LIST_DIR}/include"
    "${CMAKE_CURRENT_LIST_DIR}/third_party/toml11")
target_compile_features(mkw_runtime_config_tests PRIVATE cxx_std_20)
add_test(NAME mkw_runtime_config_tests COMMAND mkw_runtime_config_tests)

# Bluetooth passthrough's IOS module against a fake adapter and fake guest memory.
add_executable(nsmbw_bt_bridge_tests
    "${CMAKE_CURRENT_LIST_DIR}/tests/bt_bridge_tests.cpp"
    "${CMAKE_CURRENT_LIST_DIR}/src/bt/bt_hci_bridge.cpp")
target_include_directories(nsmbw_bt_bridge_tests PRIVATE "${CMAKE_CURRENT_LIST_DIR}/include")
target_compile_features(nsmbw_bt_bridge_tests PRIVATE cxx_std_17)
set_target_properties(nsmbw_bt_bridge_tests PROPERTIES UNITY_BUILD OFF)
add_test(NAME nsmbw_bt_bridge_tests COMMAND nsmbw_bt_bridge_tests)

add_executable(nsmbw_combo_engine_tests "${CMAKE_CURRENT_LIST_DIR}/tests/combo_engine_tests.cpp")
target_include_directories(nsmbw_combo_engine_tests PRIVATE "${CMAKE_CURRENT_LIST_DIR}/include")
target_compile_features(nsmbw_combo_engine_tests PRIVATE cxx_std_17)
add_test(NAME nsmbw_combo_engine_tests COMMAND nsmbw_combo_engine_tests)

add_executable(mkw_nand_save_tests "${CMAKE_CURRENT_LIST_DIR}/tests/nand_save_tests.cpp")
target_include_directories(mkw_nand_save_tests PRIVATE "${CMAKE_CURRENT_LIST_DIR}/include")
target_compile_features(mkw_nand_save_tests PRIVATE cxx_std_17)
add_test(NAME mkw_nand_save_tests COMMAND mkw_nand_save_tests)

add_executable(mkw_nand_settings_tests "${CMAKE_CURRENT_LIST_DIR}/tests/nand_settings_tests.cpp")
find_package(Threads REQUIRED)
target_link_libraries(mkw_nand_settings_tests PRIVATE Threads::Threads)
target_include_directories(mkw_nand_settings_tests PRIVATE "${CMAKE_CURRENT_LIST_DIR}/include")
target_compile_features(mkw_nand_settings_tests PRIVATE cxx_std_17)
add_test(NAME mkw_nand_settings_tests COMMAND mkw_nand_settings_tests)

add_executable(mkw_sc_serial_tests "${CMAKE_CURRENT_LIST_DIR}/tests/sc_serial_tests.cpp")
target_include_directories(mkw_sc_serial_tests PRIVATE "${CMAKE_CURRENT_LIST_DIR}/include")
target_compile_features(mkw_sc_serial_tests PRIVATE cxx_std_17)
add_test(NAME mkw_sc_serial_tests COMMAND mkw_sc_serial_tests)

# The input expression engine is self-contained, so it can be exercised without
# linking the runtime or SDL.
add_executable(mkw_input_expr_tests
    "${CMAKE_CURRENT_LIST_DIR}/tests/test_expr.cpp"
    "${CMAKE_CURRENT_LIST_DIR}/src/input_expr.cpp")
target_include_directories(mkw_input_expr_tests PRIVATE "${CMAKE_CURRENT_LIST_DIR}/include")
target_compile_features(mkw_input_expr_tests PRIVATE cxx_std_17)
add_test(NAME mkw_input_expr_tests COMMAND mkw_input_expr_tests)

# HostContext deliberately keeps the platform-specific context primitive out
# of fiber_manager.cpp. Exercise the Linux libco handoff directly so future
# refactors cannot silently remove its headers, implementation, or link edge.
if(MKW_PLATFORM_LINUX)
    add_executable(mkw_linux_host_context_tests
        "${CMAKE_CURRENT_LIST_DIR}/tests/host_context_tests.cpp"
        "${CMAKE_CURRENT_LIST_DIR}/src/host_context.cpp")
    target_include_directories(mkw_linux_host_context_tests PRIVATE
        "${CMAKE_CURRENT_LIST_DIR}/include"
        "${CMAKE_CURRENT_LIST_DIR}/third_party/libco")
    target_compile_features(mkw_linux_host_context_tests PRIVATE cxx_std_17)
    target_link_libraries(mkw_linux_host_context_tests PRIVATE mkw::libco)
    add_test(NAME mkw_linux_host_context_tests COMMAND mkw_linux_host_context_tests)
endif()

if(MKW_PLATFORM_MACOS)
    # Exercise the public host-memory contracts separately from translated products.
    if(MKW_PLATFORM_MACOS_ARM64)
        # Apple Silicon's context ABI is implemented by the local assembly backend.
        enable_language(ASM)
        add_executable(mkw_macos_context_abi_tests
            "${CMAKE_CURRENT_LIST_DIR}/tests/macos_context_abi_tests.cpp"
            "${CMAKE_CURRENT_LIST_DIR}/src/platform/macos/co_switch.S")
        target_compile_features(mkw_macos_context_abi_tests PRIVATE cxx_std_17)
        add_test(NAME mkw_macos_context_abi_tests COMMAND mkw_macos_context_abi_tests)

        add_executable(mkw_macos_host_context_tests
            "${CMAKE_CURRENT_LIST_DIR}/tests/host_context_tests.cpp"
            "${CMAKE_CURRENT_LIST_DIR}/src/host_context.cpp"
            "${CMAKE_CURRENT_LIST_DIR}/src/platform/macos/co_switch.S")
        target_include_directories(mkw_macos_host_context_tests PRIVATE "${CMAKE_CURRENT_LIST_DIR}/include")
    else()
        # Intel macOS follows the same System V AMD64 libco path as Linux.
        add_executable(mkw_macos_host_context_tests
            "${CMAKE_CURRENT_LIST_DIR}/tests/host_context_tests.cpp"
            "${CMAKE_CURRENT_LIST_DIR}/src/host_context.cpp")
        target_include_directories(mkw_macos_host_context_tests PRIVATE
            "${CMAKE_CURRENT_LIST_DIR}/include"
            "${CMAKE_CURRENT_LIST_DIR}/third_party/libco")
        target_link_libraries(mkw_macos_host_context_tests PRIVATE mkw::libco)
    endif()
    target_compile_features(mkw_macos_host_context_tests PRIVATE cxx_std_17)
    add_test(NAME mkw_macos_host_context_tests COMMAND mkw_macos_host_context_tests)

    add_executable(mkw_macos_guest_flat_memory_tests
        "${CMAKE_CURRENT_LIST_DIR}/tests/macos_guest_flat_memory_tests.cpp"
        "${CMAKE_CURRENT_LIST_DIR}/src/guest_flat_memory_macos.cpp")
    target_include_directories(mkw_macos_guest_flat_memory_tests PRIVATE "${CMAKE_CURRENT_LIST_DIR}/include")
    target_compile_features(mkw_macos_guest_flat_memory_tests PRIVATE cxx_std_17)
    add_test(NAME mkw_macos_guest_flat_memory_tests COMMAND mkw_macos_guest_flat_memory_tests)

    add_executable(mkw_macos_external_audio_tests
        "${CMAKE_CURRENT_LIST_DIR}/tests/macos_external_audio_tests.cpp"
        "${CMAKE_CURRENT_LIST_DIR}/src/external_audio_macos.cpp")
    target_include_directories(mkw_macos_external_audio_tests PRIVATE "${CMAKE_CURRENT_LIST_DIR}/include")
    target_compile_features(mkw_macos_external_audio_tests PRIVATE cxx_std_17)
    add_test(NAME mkw_macos_external_audio_tests COMMAND mkw_macos_external_audio_tests)
endif()

# The translator emits the complete, content-addressed source graph. Consuming
# this one manifest keeps configure independent of the 28k generated function
# files and of optional Retro Rewind artifacts such as code.map.
if(MKW_BUILD_PRODUCTS)
    set(MKW_GENERATED_DIR "${CMAKE_CURRENT_LIST_DIR}/../generated"
        CACHE PATH "Directory holding the translator output for this product")
    if(NSMBW_PRODUCT AND EXISTS "${MKW_GENERATED_DIR}/RuntimeConfig.h")
        file(STRINGS "${MKW_GENERATED_DIR}/RuntimeConfig.h" MKW_GENERATED_PRODUCT LIMIT_COUNT 1)
        if(NSMBW_PRODUCT STREQUAL "newer")
            if(NOT MKW_GENERATED_PRODUCT MATCHES "Newer" OR MKW_GENERATED_PRODUCT MATCHES "Holiday"
               OR MKW_GENERATED_PRODUCT MATCHES "Falling Leaf" OR MKW_GENERATED_PRODUCT MATCHES "Another"
               OR MKW_GENERATED_PRODUCT MATCHES "Summer Sun")
                message(FATAL_ERROR
                    "${MKW_GENERATED_DIR} does not contain the Newer translation. "
                    "Use generated-newer/ for NSMBW_PRODUCT=newer.")
            endif()
        elseif(NSMBW_PRODUCT STREQUAL "holiday")
            if(NOT MKW_GENERATED_PRODUCT MATCHES "Holiday")
                message(FATAL_ERROR
                    "${MKW_GENERATED_DIR} does not contain the Holiday Special translation. "
                    "Use generated-holiday/ for NSMBW_PRODUCT=holiday.")
            endif()
        elseif(NSMBW_PRODUCT STREQUAL "fallingleaf")
            if(NOT MKW_GENERATED_PRODUCT MATCHES "Falling Leaf")
                message(FATAL_ERROR
                    "${MKW_GENERATED_DIR} does not contain the Falling Leaf translation. "
                    "Use generated-fallingleaf/ for NSMBW_PRODUCT=fallingleaf.")
            endif()
        elseif(NSMBW_PRODUCT STREQUAL "another")
            if(NOT MKW_GENERATED_PRODUCT MATCHES "Another")
                message(FATAL_ERROR
                    "${MKW_GENERATED_DIR} does not contain the Another translation. "
                    "Use generated-another/ for NSMBW_PRODUCT=another.")
            endif()
        elseif(NSMBW_PRODUCT STREQUAL "summersun")
            if(NOT MKW_GENERATED_PRODUCT MATCHES "Summer Sun")
                message(FATAL_ERROR
                    "${MKW_GENERATED_DIR} does not contain the Summer Sun translation. "
                    "Use generated-summersun/ for NSMBW_PRODUCT=summersun.")
            endif()
        elseif(NSMBW_PRODUCT STREQUAL "vanilla")
            if(MKW_GENERATED_PRODUCT MATCHES "Newer" OR MKW_GENERATED_PRODUCT MATCHES "Another"
               OR MKW_GENERATED_PRODUCT MATCHES "Summer Sun")
                message(FATAL_ERROR
                    "${MKW_GENERATED_DIR} contains a mod translation. "
                    "Use generated/ for the base game.")
            endif()
        endif()
    endif()
    set(MKW_TRANSLATED_SHARD_MANIFEST "${MKW_GENERATED_DIR}/build_shards/shards.cmake")
    # The prebuilt export only needs the aurora/third-party closure configured above, so a
    # packaging machine without a translation stops here instead of failing.
    if(MKW_NATIVE_PREBUILT_EXPORT_DIR AND NOT EXISTS "${MKW_TRANSLATED_SHARD_MANIFEST}")
        message(STATUS "No translator shard manifest; configuring the native prebuilt export only")
        return()
    endif()
    if(NOT EXISTS "${MKW_TRANSLATED_SHARD_MANIFEST}")
        message(FATAL_ERROR
            "Missing translator-owned shard manifest: ${MKW_TRANSLATED_SHARD_MANIFEST}. "
            "Run Translator.Cli emit-build-shards first; see translator/README.md.")
    endif()
    include("${MKW_TRANSLATED_SHARD_MANIFEST}")
    set(MKW_HAVE_RETRO_REWIND ${MKW_HAVE_RETRO_REWIND_SHARDS})
    message(STATUS
        "Translator graph: ${MKW_SHARED_BASE_FUNCTION_COUNT}/${MKW_BASE_FUNCTION_COUNT} base functions shared; "
        "${MKW_PROFILE_SENSITIVE_CALLER_COUNT} profile-sensitive callers; "
        "${MKW_RETRO_REWIND_FUNCTION_COUNT} Retro Rewind functions")

    if(MKW_PLATFORM_ANDROID)
        # Loads a GPU driver the user picked in place of the phone's own (src/android/gpu_driver.cpp).
        # Never linked into the product: linkernsbypass, inside it, changes memory protections and reads
        # the linker's code as soon as it loads, which only someone who picked a driver should run. It
        # and the two hook libraries are files of their own, shipped as assets and opened on demand.
        set(MKW_SAVED_BUILD_SHARED_LIBS ${BUILD_SHARED_LIBS})
        set(BUILD_SHARED_LIBS ON)
        add_subdirectory("${CMAKE_CURRENT_LIST_DIR}/third_party/libadrenotools"
            "${CMAKE_BINARY_DIR}/libadrenotools" EXCLUDE_FROM_ALL)
        set(BUILD_SHARED_LIBS ${MKW_SAVED_BUILD_SHARED_LIBS})
    endif()

    set(MKW_RUNTIME_SOURCE_DIR "${CMAKE_CURRENT_LIST_DIR}")
    if(MKW_PLATFORM_SWITCH)
        # Prebuilt Dawn Switch + Mesa NVK archives (SwitchGraphics.cmake
        # documents the recipes). mkw_switch_nvk carries the Vulkan driver;
        # Dawn itself comes from the system provider above (same ref).
        include("${CMAKE_CURRENT_LIST_DIR}/cmake/SwitchGraphics.cmake")
    endif()
    include("${CMAKE_CURRENT_LIST_DIR}/cmake/PublicProducts.cmake")
else()
    if(MKW_PLATFORM_MACOS)
        # Compile-only audit of native runtime sources. It deliberately avoids
        # translated products until their host dependencies are portable.
        # These sources depend on RuntimeConfig.h, which is emitted for
        # a particular game by the translator and is intentionally unavailable
        # in this platform-only configuration.
        set(MKW_MACOS_NATIVE_AUDIT_SOURCES ${SOURCES})
        list(REMOVE_ITEM MKW_MACOS_NATIVE_AUDIT_SOURCES
            "${CMAKE_CURRENT_LIST_DIR}/src/abi_bridge.cpp"
            "${CMAKE_CURRENT_LIST_DIR}/src/hle/os/os_alarm.cpp")
        add_library(mkw_macos_native_compile OBJECT ${MKW_MACOS_NATIVE_AUDIT_SOURCES})
        target_include_directories(mkw_macos_native_compile PRIVATE
            "${CMAKE_CURRENT_LIST_DIR}/include" "${CMAKE_CURRENT_LIST_DIR}/src"
            "${CMAKE_CURRENT_LIST_DIR}/.." "${CMAKE_CURRENT_LIST_DIR}/../aurora-main/include")
        target_compile_features(mkw_macos_native_compile PRIVATE cxx_std_20)
        target_compile_definitions(mkw_macos_native_compile PRIVATE SDL_MAIN_HANDLED TARGET_PC)
        target_link_libraries(mkw_macos_native_compile PRIVATE
            aurora::gx aurora::pad aurora::si aurora::vi aurora::mtx
            mkw::pugixml mkw::lzma mkw::toml11 mkw::cryptopp mkw::mbedtls)
        if(MKW_PLATFORM_MACOS_X86_64)
            target_link_libraries(mkw_macos_native_compile PRIVATE mkw::libco)
            # Keep this compile-only audit on the same Haswell-era x86-64-v3
            # baseline as the translated product. PPC paired FMA helpers use
            # FMA intrinsics and intentionally cannot compile for plain x86-64.
            target_compile_options(mkw_macos_native_compile PRIVATE -march=x86-64-v3)
        endif()
        set_target_properties(mkw_macos_native_compile PROPERTIES UNITY_BUILD OFF)
    endif()
    if(MKW_PLATFORM_SWITCH)
        # Compile-only audit of native runtime sources for devkitA64, mirroring
        # the macOS audit above. Same generated-header exclusions: these sources
        # depend on RuntimeConfig.h, which is emitted for a particular
        # game by the translator and is intentionally unavailable in this
        # platform-only configuration.
        set(MKW_SWITCH_NATIVE_AUDIT_SOURCES ${SOURCES})
        list(REMOVE_ITEM MKW_SWITCH_NATIVE_AUDIT_SOURCES
            "${CMAKE_CURRENT_LIST_DIR}/src/abi_bridge.cpp"
            "${CMAKE_CURRENT_LIST_DIR}/src/hle/os/os_alarm.cpp")
        # Unlike macOS this stays hermetic: it links no aurora/mkw
        # libraries, so a products-off configure never builds Dawn or its
        # vendored abseil (which cannot compile for newlib). Header-only
        # include paths below mirror the Switch sweep recipe in sweep_flags.
        # System-provider configures (Aurora product stage) do not
        # vendor-fetch SDL, so _deps/sdl-src is absent there; use the
        # prebuilt target's includes instead.
        if(TARGET SDL3::SDL3-static)
            set(MKW_SWITCH_SDL_INCLUDE_DIRS
                $<TARGET_PROPERTY:SDL3::SDL3-static,INTERFACE_INCLUDE_DIRECTORIES>)
        else()
            set(MKW_SWITCH_SDL_INCLUDE_DIRS "${CMAKE_BINARY_DIR}/_deps/sdl-src/include")
        endif()
        add_library(mkw_switch_native_compile OBJECT ${MKW_SWITCH_NATIVE_AUDIT_SOURCES})
        target_include_directories(mkw_switch_native_compile PRIVATE
            "${CMAKE_CURRENT_LIST_DIR}/include" "${CMAKE_CURRENT_LIST_DIR}/src"
            "${CMAKE_CURRENT_LIST_DIR}/.." "${CMAKE_CURRENT_LIST_DIR}/../aurora-main/include"
            "${CMAKE_CURRENT_LIST_DIR}/third_party"
            "${CMAKE_CURRENT_LIST_DIR}/third_party/toml11"
            "${CMAKE_CURRENT_LIST_DIR}/third_party/pugixml"
            "${CMAKE_CURRENT_LIST_DIR}/src/platform/switch"
            ${MKW_SWITCH_SDL_INCLUDE_DIRS}
            "${CMAKE_BINARY_DIR}/_deps/mkw_mbedtls_upstream-src/include"
            "${CMAKE_BINARY_DIR}/_deps/imgui-src"
            "${CMAKE_BINARY_DIR}/_deps/xxhash-src"
            "${MKW_SWITCH_PORTLIBS}/include")
        target_compile_features(mkw_switch_native_compile PRIVATE cxx_std_20)
        target_compile_definitions(mkw_switch_native_compile PRIVATE
            SDL_MAIN_HANDLED TARGET_PC NOMINMAX
            MBEDTLS_NO_PLATFORM_ENTROPY MBEDTLS_ENTROPY_HARDWARE_ALT
            MBEDTLS_PLATFORM_MS_TIME_ALT MBEDTLS_TIMING_ALT MBEDTLS_PLATFORM_IS_UNIXLIKE)
        set_target_properties(mkw_switch_native_compile PROPERTIES UNITY_BUILD OFF)
    endif()
    add_custom_target(mkw_platform_paths_check DEPENDS mkw_platform)
    message(STATUS "Translated product targets disabled (MKW_BUILD_PRODUCTS=OFF)")
endif()

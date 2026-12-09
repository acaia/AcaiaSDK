# Copyright 2026 Acaia Corp.
# SPDX-License-Identifier: Apache-2.0

cmake_minimum_required(VERSION 3.20)

# The version lives in include/acaia/version.h, so that a build without CMake has it too.
file(STRINGS "${CMAKE_CURRENT_SOURCE_DIR}/include/acaia/version.h" acaia_version_lines
     REGEX "^#define ACAIA_VERSION_(MAJOR|MINOR|PATCH) [0-9]+$")
foreach(line IN LISTS acaia_version_lines)
  string(REGEX MATCH "ACAIA_VERSION_(MAJOR|MINOR|PATCH) ([0-9]+)" _ "${line}")
  set(acaia_version_${CMAKE_MATCH_1} "${CMAKE_MATCH_2}")
endforeach()

project(acaia
  VERSION ${acaia_version_MAJOR}.${acaia_version_MINOR}.${acaia_version_PATCH}
  DESCRIPTION "Acaia SDK for C: weight, tare, timer, and battery of Acaia scales"
  LANGUAGES C)

if(CMAKE_SOURCE_DIR STREQUAL PROJECT_SOURCE_DIR)
  set(acaia_top_level ON)
else()
  set(acaia_top_level OFF)
endif()

if(CMAKE_SYSTEM_NAME STREQUAL "Linux")
  set(acaia_on_linux ON)
else()
  set(acaia_on_linux OFF)
endif()

option(ACAIA_BUILD_TESTS "Build the unit tests" ${acaia_top_level})
option(ACAIA_BUILD_LINUX "Build acaia_linux, the BlueZ transport (Linux only)" ${acaia_on_linux})
option(ACAIA_BUILD_EXAMPLES "Build the examples" OFF)
option(ACAIA_WARNINGS_AS_ERRORS "Treat compiler warnings as errors" ${acaia_top_level})
option(ACAIA_SANITIZE "Build with AddressSanitizer and UndefinedBehaviorSanitizer" OFF)
option(ACAIA_COVERAGE "Build with coverage instrumentation (GCC or Clang)" OFF)
option(ACAIA_TEST_LINUX_MOCK
  "Test the Linux transport against a mock of BlueZ (needs dbus-daemon and Python 3 with dbus and gi)"
  OFF)

if(ACAIA_BUILD_LINUX AND NOT acaia_on_linux)
  message(FATAL_ERROR "ACAIA_BUILD_LINUX needs Linux: the transport uses BlueZ.")
endif()

include(GNUInstallDirs)

# Warnings and instrumentation for the targets of this project.
add_library(acaia_options INTERFACE)
target_compile_options(acaia_options INTERFACE
  $<$<OR:$<C_COMPILER_ID:GNU>,$<C_COMPILER_ID:Clang>,$<C_COMPILER_ID:AppleClang>>:
    -Wall -Wextra -Wpedantic -Wshadow -Wconversion -Wstrict-prototypes>
  $<$<C_COMPILER_ID:MSVC>:/W4>)
if(ACAIA_WARNINGS_AS_ERRORS)
  target_compile_options(acaia_options INTERFACE
    $<$<OR:$<C_COMPILER_ID:GNU>,$<C_COMPILER_ID:Clang>,$<C_COMPILER_ID:AppleClang>>:-Werror>
    $<$<C_COMPILER_ID:MSVC>:/WX>)
endif()
if(ACAIA_SANITIZE)
  target_compile_options(acaia_options INTERFACE
    -fsanitize=address,undefined -fno-sanitize-recover=all -fno-omit-frame-pointer)
  target_link_options(acaia_options INTERFACE -fsanitize=address,undefined)
endif()
if(ACAIA_COVERAGE)
  target_compile_options(acaia_options INTERFACE --coverage -O0)
  target_link_options(acaia_options INTERFACE --coverage)
endif()

# The core library: portable C99, no allocation, no I/O.
add_library(acaia
  src/assembler.c
  src/common.c
  src/messages.c
  src/model.c
  src/protocol.c
  src/session.c)
add_library(acaia::acaia ALIAS acaia)
set_target_properties(acaia PROPERTIES
  C_STANDARD 99
  C_STANDARD_REQUIRED ON
  C_EXTENSIONS OFF
  VERSION ${PROJECT_VERSION}
  SOVERSION ${PROJECT_VERSION_MAJOR})
target_include_directories(acaia PUBLIC
  $<BUILD_INTERFACE:${CMAKE_CURRENT_SOURCE_DIR}/include>
  $<INSTALL_INTERFACE:${CMAKE_INSTALL_INCLUDEDIR}>)
target_link_libraries(acaia PRIVATE $<BUILD_INTERFACE:acaia_options>)

set(acaia_install_targets acaia)

# The Linux transport: BlueZ over the system D-Bus, through sd-bus.
if(ACAIA_BUILD_LINUX)
  find_package(PkgConfig REQUIRED)
  pkg_check_modules(ACAIA_SYSTEMD REQUIRED IMPORTED_TARGET libsystemd)
  add_library(acaia_linux
    src/linux/bus.c
    src/linux/connect.c
    src/linux/loop.c
    src/linux/scan.c
    src/linux/scan_list.c
    src/linux/scan_window.c)
  add_library(acaia::acaia_linux ALIAS acaia_linux)
  set_target_properties(acaia_linux PROPERTIES
    C_STANDARD 99
    C_STANDARD_REQUIRED ON
    C_EXTENSIONS OFF
    VERSION ${PROJECT_VERSION}
    SOVERSION ${PROJECT_VERSION_MAJOR})
  target_link_libraries(acaia_linux
    PUBLIC acaia
    PRIVATE PkgConfig::ACAIA_SYSTEMD $<BUILD_INTERFACE:acaia_options>)
  list(APPEND acaia_install_targets acaia_linux)
endif()

if(ACAIA_BUILD_TESTS)
  enable_testing()
  add_subdirectory(tests)
endif()

if(ACAIA_BUILD_EXAMPLES)
  add_subdirectory(examples/porting)
  if(ACAIA_BUILD_LINUX)
    add_subdirectory(examples/linux-cli)
  endif()
endif()

# Installation, with a package configuration for find_package(acaia).
include(CMakePackageConfigHelpers)
install(TARGETS ${acaia_install_targets} EXPORT acaiaTargets
  ARCHIVE DESTINATION ${CMAKE_INSTALL_LIBDIR}
  LIBRARY DESTINATION ${CMAKE_INSTALL_LIBDIR}
  RUNTIME DESTINATION ${CMAKE_INSTALL_BINDIR}
  INCLUDES DESTINATION ${CMAKE_INSTALL_INCLUDEDIR})
if(ACAIA_BUILD_LINUX)
  install(DIRECTORY include/acaia DESTINATION ${CMAKE_INSTALL_INCLUDEDIR})
else()
  install(DIRECTORY include/acaia DESTINATION ${CMAKE_INSTALL_INCLUDEDIR}
    PATTERN "linux.h" EXCLUDE)
endif()
set(acaia_cmake_dir ${CMAKE_INSTALL_LIBDIR}/cmake/acaia)
install(EXPORT acaiaTargets NAMESPACE acaia:: DESTINATION ${acaia_cmake_dir})
set(ACAIA_WITH_LINUX ${ACAIA_BUILD_LINUX})
configure_package_config_file(cmake/acaiaConfig.cmake.in
  ${CMAKE_CURRENT_BINARY_DIR}/acaiaConfig.cmake
  INSTALL_DESTINATION ${acaia_cmake_dir})
write_basic_package_version_file(${CMAKE_CURRENT_BINARY_DIR}/acaiaConfigVersion.cmake
  COMPATIBILITY SameMinorVersion)
install(FILES
  ${CMAKE_CURRENT_BINARY_DIR}/acaiaConfig.cmake
  ${CMAKE_CURRENT_BINARY_DIR}/acaiaConfigVersion.cmake
  DESTINATION ${acaia_cmake_dir})

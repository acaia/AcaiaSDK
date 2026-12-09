# Copyright 2026 Acaia Corp.
# SPDX-License-Identifier: Apache-2.0

# The shared test vectors, converted to C tables at build time.
set(acaia_vectors_dir ${CMAKE_CURRENT_SOURCE_DIR}/../../protocol/vectors)
file(GLOB acaia_vector_files CONFIGURE_DEPENDS ${acaia_vectors_dir}/*.json)
add_custom_command(
  OUTPUT ${CMAKE_CURRENT_BINARY_DIR}/vectors.c
  COMMAND ${CMAKE_COMMAND}
          -DVECTORS_DIR=${acaia_vectors_dir}
          -DOUTPUT=${CMAKE_CURRENT_BINARY_DIR}/vectors.c
          -P ${CMAKE_CURRENT_SOURCE_DIR}/generate_vectors.cmake
  DEPENDS ${acaia_vector_files} ${CMAKE_CURRENT_SOURCE_DIR}/generate_vectors.cmake
  COMMENT "Converting the test vectors to C"
  VERBATIM)

add_executable(acaia_tests
  test_main.c
  test_model.c
  test_protocol.c
  test_session.c
  test_session_safety.c
  test_session_timer.c
  test_vectors.c
  support.c
  ${CMAKE_CURRENT_BINARY_DIR}/vectors.c)
set_target_properties(acaia_tests PROPERTIES C_STANDARD 99 C_STANDARD_REQUIRED ON C_EXTENSIONS OFF)
target_include_directories(acaia_tests PRIVATE ${CMAKE_CURRENT_SOURCE_DIR})
target_link_libraries(acaia_tests PRIVATE acaia acaia_options)

add_test(NAME acaia_tests COMMAND acaia_tests)

# The parts of a scan that need no D-Bus: the list of a window, and the timing of the windows.
if(ACAIA_BUILD_LINUX)
  add_executable(acaia_scan_logic_tests linux/test_scan_logic.c ../src/linux/scan_list.c
    ../src/linux/scan_window.c)
  set_target_properties(acaia_scan_logic_tests PROPERTIES
    C_STANDARD 99 C_STANDARD_REQUIRED ON C_EXTENSIONS OFF)
  target_include_directories(acaia_scan_logic_tests PRIVATE ../src/linux)
  target_link_libraries(acaia_scan_logic_tests PRIVATE acaia acaia_options)
  add_test(NAME acaia_scan_logic_tests COMMAND acaia_scan_logic_tests)
endif()

# The Linux transport, against a mock of BlueZ on a private bus.
if(ACAIA_BUILD_LINUX AND ACAIA_TEST_LINUX_MOCK)
  add_executable(acaia_linux_tests linux/test_linux.c)
  set_target_properties(acaia_linux_tests PROPERTIES
    C_STANDARD 99 C_STANDARD_REQUIRED ON C_EXTENSIONS OFF)
  target_link_libraries(acaia_linux_tests PRIVATE acaia_linux PkgConfig::ACAIA_SYSTEMD acaia_options)
  add_test(NAME acaia_linux_tests
    COMMAND bash ${CMAKE_CURRENT_SOURCE_DIR}/linux/run_mock_tests.sh
            $<TARGET_FILE:acaia_linux_tests> ${CMAKE_CURRENT_SOURCE_DIR}/linux/mock_bluez.py)
  set_tests_properties(acaia_linux_tests PROPERTIES TIMEOUT 60)
endif()

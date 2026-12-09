# Copyright 2026 Acaia Corp.
# SPDX-License-Identifier: Apache-2.0

add_executable(acaia-cli main.c)
set_target_properties(acaia-cli PROPERTIES
  C_STANDARD 99 C_STANDARD_REQUIRED ON C_EXTENSIONS OFF)
target_link_libraries(acaia-cli PRIVATE acaia acaia_linux acaia_options)

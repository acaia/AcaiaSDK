# Copyright 2026 Acaia Corp.
# SPDX-License-Identifier: Apache-2.0

add_executable(acaia_porting_example porting.c)
set_target_properties(acaia_porting_example PROPERTIES
  C_STANDARD 99 C_STANDARD_REQUIRED ON C_EXTENSIONS OFF)
target_link_libraries(acaia_porting_example PRIVATE acaia acaia_options)

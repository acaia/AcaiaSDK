/*
 * Copyright 2026 Acaia Corp.
 * SPDX-License-Identifier: Apache-2.0
 */

/**
 * @file visibility.h
 * Marks functions that the sources of a library share but that are not part of its API. Not
 * installed.
 */

#ifndef ACAIA_VISIBILITY_H
#define ACAIA_VISIBILITY_H

/**
 * Put before the declaration of a function that is shared between the source files of a library
 * but is not part of its API. GCC and Clang keep such a function out of the symbols a shared
 * library exports. Other compilers, and static builds, see nothing, so a firmware build that
 * compiles the sources directly works with any C99 compiler.
 */
#if defined(__GNUC__) || defined(__clang__)
#define ACAIA_INTERNAL __attribute__((visibility("hidden")))
#else
#define ACAIA_INTERNAL
#endif

#endif /* ACAIA_VISIBILITY_H */

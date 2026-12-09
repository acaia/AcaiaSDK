/*
 * Copyright 2026 Acaia Corp.
 * SPDX-License-Identifier: Apache-2.0
 */

/**
 * @file version.h
 * The version of the Acaia C SDK.
 *
 * The CMake build reads the version from this file, so it is the only place to change it.
 */

#ifndef ACAIA_VERSION_H
#define ACAIA_VERSION_H

/** The major version. It changes when the API changes in a way that is not compatible. */
#define ACAIA_VERSION_MAJOR 1

/** The minor version. It changes when the API gains something new. */
#define ACAIA_VERSION_MINOR 0

/** The patch version. It changes for fixes that leave the API as it is. */
#define ACAIA_VERSION_PATCH 0

/** The version as a string, for example "1.0.0". */
#define ACAIA_VERSION_STRING "1.0.0"

/** The version as one number, MAJOR * 10000 + MINOR * 100 + PATCH, for comparisons in `#if`. */
#define ACAIA_VERSION_NUMBER \
    (ACAIA_VERSION_MAJOR * 10000 + ACAIA_VERSION_MINOR * 100 + ACAIA_VERSION_PATCH)

#endif /* ACAIA_VERSION_H */

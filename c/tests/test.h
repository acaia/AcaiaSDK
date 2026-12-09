/*
 * Copyright 2026 Acaia Corp.
 * SPDX-License-Identifier: Apache-2.0
 */

/**
 * @file test.h
 * A minimal self-contained test runner: checks, test cases, and the suites of each file.
 */

#ifndef ACAIA_TEST_H
#define ACAIA_TEST_H

#include <stddef.h>
#include <stdint.h>

/**
 * Records the outcome of one check. A failure is printed with its location and the context set
 * by `test_context`.
 *
 * @param passed     Whether the check passed.
 * @param file       The source file of the check.
 * @param line       The line of the check.
 * @param expression The checked expression, as text.
 */
void test_check(int passed, const char *file, int line, const char *expression);

/**
 * Names what the following checks examine, such as a vector case, for failure messages.
 *
 * @param context A constant string, or NULL to clear it.
 */
void test_context(const char *context);

/**
 * Compares two byte strings.
 *
 * @param actual          The bytes produced.
 * @param actual_length   Their number.
 * @param expected        The bytes expected.
 * @param expected_length Their number.
 * @return 1 when they are equal, 0 otherwise.
 */
int test_bytes_equal(const uint8_t *actual, size_t actual_length, const uint8_t *expected,
                     size_t expected_length);

/** Checks that a condition holds. */
#define CHECK(condition) test_check((condition) ? 1 : 0, __FILE__, __LINE__, #condition)

/** Checks that two integers are equal. */
#define CHECK_EQ(actual, expected) \
    test_check(((long long)(actual) == (long long)(expected)) ? 1 : 0, __FILE__, __LINE__, \
               #actual " == " #expected)

/** One test: a name and the function that runs it. */
typedef struct test_case {
    /** The name, printed while the tests run. */
    const char *name;

    /** Runs the test. */
    void (*run)(void);
} test_case;

/** The tests that drive the shared test vectors. */
extern const test_case vector_tests[];
/** The number of entries in `vector_tests`. */
extern const size_t vector_test_count;

/** The tests of the building blocks: commands, frames, items, status, and arguments. */
extern const test_case protocol_tests[];
/** The number of entries in `protocol_tests`. */
extern const size_t protocol_test_count;

/** The tests of models and GATT services. */
extern const test_case model_tests[];
/** The number of entries in `model_tests`. */
extern const size_t model_test_count;

/** The tests of the session core. */
extern const test_case session_tests[];
/** The number of entries in `session_tests`. */
extern const size_t session_test_count;

/** The tests of the timer behaviour of the session core. */
extern const test_case session_timer_tests[];
/** The number of entries in `session_timer_tests`. */
extern const size_t session_timer_test_count;

/** The tests of reentrant calls, long gaps between calls, and unreported timer writes. */
extern const test_case session_safety_tests[];
/** The number of entries in `session_safety_tests`. */
extern const size_t session_safety_test_count;

#endif /* ACAIA_TEST_H */

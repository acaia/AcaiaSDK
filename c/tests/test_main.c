/*
 * Copyright 2026 Acaia Corp.
 * SPDX-License-Identifier: Apache-2.0
 */

/**
 * @file test_main.c
 * Runs every test and prints a summary. Exits with 0 when all checks pass, 1 otherwise.
 *
 * Pass a substring as the only argument to run only the tests whose names contain it.
 */

#include <stdio.h>
#include <string.h>

#include "test.h"

/** The number of checks run. */
static unsigned long checks_run;

/** The number of checks that failed. */
static unsigned long checks_failed;

/** What the current checks examine, or NULL. */
static const char *current_context;

void test_check(const int passed, const char *const file, const int line,
                const char *const expression)
{
    checks_run++;
    if (passed) {
        return;
    }
    checks_failed++;
    printf("    FAILED %s:%d: %s", file, line, expression);
    if (current_context != NULL) {
        printf(" [%s]", current_context);
    }
    printf("\n");
}

void test_context(const char *const context)
{
    current_context = context;
}

int test_bytes_equal(const uint8_t *const actual, const size_t actual_length,
                     const uint8_t *const expected, const size_t expected_length)
{
    if (actual_length != expected_length) {
        return 0;
    }
    return actual_length == 0u || memcmp(actual, expected, actual_length) == 0;
}

/** One group of tests. */
typedef struct suite {
    /** The name of the group. */
    const char *name;

    /** The tests. */
    const test_case *tests;

    /** The number of tests. */
    const size_t *count;
} suite;

/**
 * Runs the tests of one suite whose names contain `filter`.
 *
 * @param group  The suite.
 * @param filter A substring, or NULL for all tests.
 * @return The number of tests run.
 */
static unsigned long run_suite(const suite *const group, const char *const filter)
{
    unsigned long run = 0;
    for (size_t index = 0; index < *group->count; index++) {
        const test_case *const test = &group->tests[index];
        if (filter != NULL && strstr(test->name, filter) == NULL) {
            continue;
        }
        const unsigned long failed_before = checks_failed;
        test_context(NULL);
        test->run();
        printf("%s %s/%s\n", checks_failed == failed_before ? "ok  " : "FAIL", group->name,
               test->name);
        run++;
    }
    return run;
}

/**
 * Runs the tests.
 *
 * @param argc The number of arguments.
 * @param argv The arguments: optionally a name filter.
 * @return 0 when every check passed.
 */
int main(const int argc, char **const argv)
{
    const suite suites[] = {
        { "vectors", vector_tests, &vector_test_count },
        { "protocol", protocol_tests, &protocol_test_count },
        { "model", model_tests, &model_test_count },
        { "session", session_tests, &session_test_count },
        { "session_timer", session_timer_tests, &session_timer_test_count },
        { "session_safety", session_safety_tests, &session_safety_test_count },
    };
    const char *const filter = argc > 1 ? argv[1] : NULL;
    unsigned long tests_run = 0;
    for (size_t index = 0; index < sizeof(suites) / sizeof(suites[0]); index++) {
        tests_run += run_suite(&suites[index], filter);
    }
    printf("\n%lu tests, %lu checks, %lu failed\n", tests_run, checks_run, checks_failed);
    return (checks_failed == 0u && tests_run > 0u) ? 0 : 1;
}

/*
 * Copyright 2026 Acaia Corp.
 * SPDX-License-Identifier: Apache-2.0
 */

/**
 * @file test_model.c
 * Tests of the model helpers and the GATT service table.
 */

#include <string.h>

#include "acaia/acaia.h"
#include "test.h"

/**
 * Converts a UUID string to its 16 bytes in written order.
 *
 * @param text  The UUID, such as "49535343-fe7d-4ae5-8fa9-9fafd205e455".
 * @param bytes Receives the bytes.
 * @return 1 when the string has 32 hexadecimal digits, 0 otherwise.
 */
static int uuid_bytes(const char *text, uint8_t bytes[ACAIA_UUID_LENGTH])
{
    size_t digits = 0;
    memset(bytes, 0, ACAIA_UUID_LENGTH);
    for (; *text != '\0'; text++) {
        const char digit = *text;
        unsigned value = 0;
        if (digit == '-') {
            continue;
        } else if (digit >= '0' && digit <= '9') {
            value = (unsigned)(digit - '0');
        } else if (digit >= 'a' && digit <= 'f') {
            value = (unsigned)(digit - 'a' + 10);
        } else {
            return 0;
        }
        if (digits >= 2u * ACAIA_UUID_LENGTH) {
            return 0;
        }
        bytes[digits / 2u] = (uint8_t)((unsigned)bytes[digits / 2u] | (value << (digits % 2u == 0u ? 4u : 0u)));
        digits++;
    }
    return digits == 2u * ACAIA_UUID_LENGTH;
}

/** The byte arrays of every service equal its strings, and the 16-bit forms match. */
static void test_gatt_table_is_consistent(void)
{
    for (size_t index = 0; index < ACAIA_GATT_SERVICE_COUNT; index++) {
        const acaia_gatt_service *const service = acaia_gatt_service_at(index);
        uint8_t bytes[ACAIA_UUID_LENGTH];
        CHECK(service != NULL);
        if (service == NULL) {
            continue;
        }
        CHECK(uuid_bytes(service->service, bytes) &&
              memcmp(bytes, service->service_bytes, ACAIA_UUID_LENGTH) == 0);
        CHECK(uuid_bytes(service->notify, bytes) &&
              memcmp(bytes, service->notify_bytes, ACAIA_UUID_LENGTH) == 0);
        CHECK(uuid_bytes(service->write, bytes) &&
              memcmp(bytes, service->write_bytes, ACAIA_UUID_LENGTH) == 0);
        if (service->service16 != 0u) {
            CHECK_EQ((service->service_bytes[2] << 8) | service->service_bytes[3],
                     service->service16);
            CHECK_EQ((service->notify_bytes[2] << 8) | service->notify_bytes[3],
                     service->notify16);
        }
        CHECK(acaia_gatt_service_find(service->service) == service);
    }
    CHECK(acaia_gatt_service_at(ACAIA_GATT_SERVICE_COUNT) == NULL);
}

/** Services are found by any letter case and by the 16-bit form, and nothing else is. */
static void test_gatt_service_find(void)
{
    const acaia_gatt_service *const first = acaia_gatt_service_at(0);
    const acaia_gatt_service *const second = acaia_gatt_service_at(1);
    const acaia_gatt_service *const third = acaia_gatt_service_at(2);
    CHECK(acaia_gatt_service_find("1820") == first);
    CHECK(acaia_gatt_service_find("00001820-0000-1000-8000-00805F9B34FB") == first);
    CHECK(acaia_gatt_service_find("49535343-FE7D-4AE5-8FA9-9FAFD205E455") == second);
    CHECK(acaia_gatt_service_find("0000FE40-CC7A-482A-984A-7F2ED5B3E58F") == third);
    CHECK(acaia_gatt_service_find("2A80") == NULL);
    CHECK(acaia_gatt_service_find("182") == NULL);
    CHECK(acaia_gatt_service_find("18200") == NULL);
    CHECK(acaia_gatt_service_find("18G0") == NULL);
    CHECK(acaia_gatt_service_find("0000180f-0000-1000-8000-00805f9b34fb") == NULL);
    CHECK(acaia_gatt_service_find("00001820-0000-1000-8000-00805f9b34f") == NULL);
    CHECK(acaia_gatt_service_find("") == NULL);
    CHECK(acaia_gatt_service_find(NULL) == NULL);
    CHECK(strcmp(first->notify, first->write) == 0);
    CHECK(strcmp(second->notify, second->write) != 0);
}

/** Display names, timer support, and NULL names. */
static void test_model_helpers(void)
{
    CHECK(strcmp(acaia_model_name(ACAIA_MODEL_PEARL_S), "Pearl S") == 0);
    CHECK(strcmp(acaia_model_name(ACAIA_MODEL_PYXIS_2), "Pyxis2") == 0);
    CHECK(strcmp(acaia_model_name(ACAIA_MODEL_NONE), "Unknown") == 0);
    CHECK(strcmp(acaia_model_name((acaia_model)42), "Unknown") == 0);
    for (int model = ACAIA_MODEL_CINCO; model <= ACAIA_MODEL_UMBRA; model++) {
        CHECK(strcmp(acaia_model_name((acaia_model)model), "Unknown") != 0);
        CHECK_EQ(acaia_model_has_timer((acaia_model)model),
                 model != ACAIA_MODEL_UMBRA && model != ACAIA_MODEL_OTHER);
    }
    /* The name ACAIAS does not give the model, so the scale is treated as Umbra. ACAIAS-P is Pyxis2. */
    CHECK(!acaia_model_has_timer(acaia_model_from_name("ACAIAS-1A2B", 11u)));
    CHECK(acaia_model_has_timer(acaia_model_from_name("ACAIAS-P1A2B", 12u)));
    CHECK(!acaia_model_has_timer(ACAIA_MODEL_NONE));
    CHECK_EQ(acaia_model_from_name(NULL, 0u), ACAIA_MODEL_NONE);
    CHECK_EQ(acaia_model_from_name(NULL, 5u), ACAIA_MODEL_NONE);
    CHECK(!acaia_name_needs_heartbeat(NULL, 0u));
    CHECK_EQ(acaia_model_from_name("PEARLS", 5u), ACAIA_MODEL_PEARL); /* Length limits the name. */
}

const test_case model_tests[] = {
    { "gatt_table_is_consistent", test_gatt_table_is_consistent },
    { "gatt_service_find", test_gatt_service_find },
    { "model_helpers", test_model_helpers },
};

const size_t model_test_count = sizeof(model_tests) / sizeof(model_tests[0]);

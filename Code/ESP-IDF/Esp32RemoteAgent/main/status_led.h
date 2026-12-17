#pragma once

#include <stdbool.h>

#include "esp_err.h"

esp_err_t status_led_init(void);
void status_led_set_wifi(bool ready);
void status_led_set_relay(bool online);
void status_led_note_data(void);

#include "status_led.h"

#include <stdint.h>

#include "esp_log.h"
#include "esp_timer.h"
#include "led_strip.h"
#include "freertos/FreeRTOS.h"
#include "freertos/task.h"

#if CONFIG_REMOTE_AGENT_STATUS_LED_ENABLED
static const char *TAG = "StatusLed";
static led_strip_handle_t s_status_led;
static portMUX_TYPE s_lock = portMUX_INITIALIZER_UNLOCKED;
static bool s_wifi_ready;
static bool s_relay_online;
static int64_t s_blink_start_ms;
static int64_t s_data_until_ms;

typedef enum { LED_OFF, LED_RED, LED_GREEN, LED_BLUE } led_color_t;

static int64_t now_ms(void)
{
    return esp_timer_get_time() / 1000;
}

static led_color_t current_color(int64_t now)
{
    if (!s_wifi_ready) {
        return LED_RED;
    }
    if (!s_relay_online) {
        return ((now - s_blink_start_ms) / 500) % 2 ? LED_OFF : LED_RED;
    }
    return now < s_data_until_ms ? LED_BLUE : LED_GREEN;
}

// Only this task touches the strip. Network calls can block for several seconds.
static void led_task(void *arg)
{
    led_color_t last = LED_OFF;
    while (true) {
        portENTER_CRITICAL(&s_lock);
        led_color_t color = current_color(now_ms());
        portEXIT_CRITICAL(&s_lock);
        if (color != last) {
            const uint8_t level = CONFIG_REMOTE_AGENT_STATUS_LED_BRIGHTNESS;
            led_strip_set_pixel(s_status_led, 0, color == LED_RED ? level : 0,
                                color == LED_GREEN ? level : 0, color == LED_BLUE ? level : 0);
            led_strip_refresh(s_status_led);
            last = color;
        }
        vTaskDelay(pdMS_TO_TICKS(20) + 1);
    }
}
#endif

void status_led_set_wifi(bool ready)
{
#if CONFIG_REMOTE_AGENT_STATUS_LED_ENABLED
    portENTER_CRITICAL(&s_lock);
    if (s_wifi_ready != ready) {
        s_wifi_ready = ready;
        s_relay_online = false;
        s_data_until_ms = 0;
        s_blink_start_ms = now_ms();
    }
    portEXIT_CRITICAL(&s_lock);
#endif
}

void status_led_set_relay(bool online)
{
#if CONFIG_REMOTE_AGENT_STATUS_LED_ENABLED
    portENTER_CRITICAL(&s_lock);
    if (s_wifi_ready && s_relay_online != online) {
        s_relay_online = online;
        s_data_until_ms = 0;
        s_blink_start_ms = now_ms();
    }
    portEXIT_CRITICAL(&s_lock);
#endif
}

void status_led_note_data(void)
{
#if CONFIG_REMOTE_AGENT_STATUS_LED_ENABLED
    portENTER_CRITICAL(&s_lock);
    if (s_relay_online) {
        s_data_until_ms = now_ms() + 80;
    }
    portEXIT_CRITICAL(&s_lock);
#endif
}

esp_err_t status_led_init(void)
{
#if CONFIG_REMOTE_AGENT_STATUS_LED_ENABLED
    led_strip_config_t strip_config = {
        .strip_gpio_num = CONFIG_REMOTE_AGENT_STATUS_LED_GPIO,
        .max_leds = 1,
    };
    led_strip_rmt_config_t rmt_config = {
        .resolution_hz = 10 * 1000 * 1000,
        .flags.with_dma = false,
    };

    esp_err_t err = led_strip_new_rmt_device(&strip_config, &rmt_config, &s_status_led);
    if (err != ESP_OK) {
        ESP_LOGW(TAG, "status LED init failed: %s", esp_err_to_name(err));
        return err;
    }

    if (xTaskCreate(led_task, "status_led", 3072, NULL, 3, NULL) != pdPASS) {
        led_strip_del(s_status_led);
        return ESP_ERR_NO_MEM;
    }
#endif
    return ESP_OK;
}

# Porting Example

The skeleton of a firmware port: how an espresso machine, a grinder, or another device with a Bluetooth stack of its own wires in the core library. It makes no Bluetooth calls. Placeholders stand where your stack and your platform go, so that the file compiles and runs anywhere.

`porting.c` has two parts.

**The port** is what your firmware contains. Each function is called by an event of your stack:

| Function | Called by |
| --- | --- |
| `scale_on_advertisement` | Your scan callback, with the advertised name. It returns whether the device is a supported scale. |
| `scale_choose_service` | Your service discovery, with the services the device offers. It returns the service to use, chosen by discovery and not by name. |
| `scale_on_link_ready` | Your stack, once notifications are enabled on the notify characteristic. It starts the session. |
| `scale_on_notification` | Your notification callback. |
| `scale_on_timer` | The one-shot timer armed for the session's next deadline. |
| `scale_on_button` | Your buttons: tare, and start the timer. |

`on_effect` is the effect callback: it writes each command and reports timer writes with `acaia_session_timer_written`. `after_session_call` arms the timer for the next deadline, and ends the connection when a call or a write failed or the scale was lost.

The `port_` functions are the placeholders. Replace each one with the call of your platform:

| Placeholder | Replace with, for example |
| --- | --- |
| `port_now` | `k_uptime_get_32()` on Zephyr, `esp_timer_get_time() / 1000` on ESP-IDF. |
| `port_ble_write` | `bt_gatt_write_without_response` on Zephyr, `ble_gattc_write_no_rsp_flat` on NimBLE, `sd_ble_gattc_write` on the nRF5 SDK. |
| `port_timer_arm` | `k_work_reschedule` on Zephyr, `esp_timer_start_once` on ESP-IDF. |
| `port_ble_disconnect` | `bt_conn_disconnect` on Zephyr, `ble_gap_terminate` on NimBLE. |

The port uses one static `scale_port`, with no allocation. Call its functions from one task, or move each event to that task first: a session is not thread-safe.

**The simulation**, `main`, drives the port as a stack and a scale would: an advertisement, service discovery, the link becoming ready, the timer at 150 ms, a weight frame split over two notifications, and the two buttons.

## Run it

```sh
cd c
cmake -S . -B build -DACAIA_BUILD_EXAMPLES=ON -DACAIA_BUILD_LINUX=OFF
cmake --build build
./build/examples/porting/acaia_porting_example
```

It prints each write, each event, and each timer it arms:

```text
advertisement "PEARLS-1A2B"
service 49535343-fe7d-4ae5-8fa9-9fafd205e455, notify 49535343-1e4d-4bd9-ba61-23c647249616, write 49535343-8841-43f4-a8d4-ecbe34729bb3
link ready at 0 ms
  write 20 bytes: EF DD 0B 30 31 32 33 34 35 36 37 38 39 30 31 32 33 34 9A 6D
  timer armed for 150 ms
timer at 150 ms
  write 14 bytes: EF DD 0C 09 00 01 01 02 02 05 03 04 15 06
  timer armed for 850 ms
notifications at 180 ms
  timer armed for 820 ms
  ready
  weight 12.6 g
  timer armed for 5000 ms
buttons at 200 ms
  write 6 bytes: EF DD 04 00 00 00
  timer armed for 4980 ms
  write 7 bytes: EF DD 0D 00 00 00 00
  timer armed for 4980 ms
```

The first write is identify, and the second, 150 ms later, is the notification request. The session is ready once the scale has sent a frame. The last two writes are tare and the start of the timer. The [protocol specification](../../../protocol/acaia-open-protocol.md) describes each frame.

The example builds with the other examples, with the same warnings as the library and `-Werror`, so the skeleton stays in step with the API.

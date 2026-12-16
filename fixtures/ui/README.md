# UI fixtures

- `specs/*.json` are copies of the UIX specs in Resonite.Objects `fixtures/uix`, and `specs/*.rcode` are the same interfaces written as ui blocks by `resonite-code ui print`. The copies can drift from Objects: its pair test holds the two sets together.
- `press_action_cases.json` lists button press actions on a few target elements, and `press_actions_engine.json` holds the components the engine's UIX builder attached for each, captured from a real client with `testing/engine_probes/rcode_press_capture.py` in the Hive workspace. `PressActionParityTests` holds the written components to that capture.

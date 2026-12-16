# UI fixtures

- `specs/*.json` are copies of the UIX specs in Resonite.Objects `fixtures/uix`, and `specs/*.rcode` are the same interfaces written as ui blocks by `resonite-code ui print`. The copies can drift from Objects: its pair test holds the two sets together.
- `uix-vocabulary.json` is a copy of Resonite.Objects `fixtures/uix/uix-vocabulary.json`, written by `resonite-objects uix-vocabulary --out FILE`: the element types, props, style keys and value types a spec may name. `UiVocabulary` reads it, `ui-vocabulary` findings come from it, and `UiVocabularyTests` fails when a listed name is refused.
- `press_action_cases.json` lists button press actions on a few target elements, and `press_actions_engine.json` holds the components the engine's UIX builder attached for each, captured from a real client with `testing/engine_probes/rcode_press_capture.py` in the Hive workspace. `PressActionParityTests` holds the written components to that capture.

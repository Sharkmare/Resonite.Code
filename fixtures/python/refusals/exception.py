with graph("Loose"):
    with when(ButtonEvents().Pressed):
        try:
            StartAsyncTask()
        except Exception:
            pass
        raise Exception()

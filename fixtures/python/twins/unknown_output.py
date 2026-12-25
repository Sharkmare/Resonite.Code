with graph("Loose"):
    runs(HostUser())
    button = ButtonEvents()
    spot = button.GlobalPosition
    with when(button.Clicked):
        with StartAsyncTask() as _:
            with _.Done:
                pass

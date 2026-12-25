with graph("Loose"):
    with when(ButtonEvents().Pressed):
        while True:
            StartAsyncTask()
        for user in users:
            StartAsyncTask()

"""Ganchos para console_server.py (SwitchDevice): datos en vivo y ping/traceroute.

    async def before_command(self, line): return await console_glue.before_command(self, line)
    async def after_command(self, console): return await console_glue.after_command(self, console)

`device` = IOSDevice de console_server (.session y .docker(argv, timeout) -> (rc, out, err)).
"""


async def before_command(device, line):
    msgs = []
    for key, argv in device.session.refresh_plan(line):
        rc, out, _ = await device.docker(argv)
        if rc == 0:
            msg = device.session.apply_refresh(key, out)
            if key != "links" and msg:
                msgs.append(msg)
    await device.apply_pending()                                # err-disable, l3, etc.
    return "\n".join(msgs)


async def after_command(device, console):
    job = console.s.take_job()                                  # consola o sesión vty
    if job is None:
        return ""
    await console.writer.drain()
    rc, out, err = await device.docker(job["argv"], timeout=job["timeout"])
    return job["format"](out + "\n" + err)

export async function tryRunWithLock(lockName, cooldownMs, dotNetHelper, methodName) {
    if (!navigator.onLine) {
        return false;
    }

    const storageKey = `${lockName}_lastSync`;
    const isCooldownActive = () => {
        if (cooldownMs <= 0) {
            return false;
        }
        const lastSync = Number(localStorage.getItem(storageKey) || 0);
        return (Date.now() - lastSync) < cooldownMs;
    };

    if (isCooldownActive()) {
        return false;
    }

    if (!navigator.locks) {
        localStorage.setItem(storageKey, Date.now().toString());
        await dotNetHelper.invokeMethodAsync(methodName);
        localStorage.setItem(storageKey, Date.now().toString());
        return true;
    }

    let acquired = false;
    await navigator.locks.request(lockName, { ifAvailable: true }, async (lock) => {
        if (!lock || isCooldownActive()) {
            return;
        }

        acquired = true;
        localStorage.setItem(storageKey, Date.now().toString());
        await dotNetHelper.invokeMethodAsync(methodName);
        localStorage.setItem(storageKey, Date.now().toString());
    });

    return acquired;
}
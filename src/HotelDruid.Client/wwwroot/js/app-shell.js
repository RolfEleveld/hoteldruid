window.hotelDruidApp = {
    setBadge: async function (count) {
        if (!navigator.setAppBadge)
            return;
        try {
            if (count > 0)
                await navigator.setAppBadge(count);
            else
                await navigator.clearAppBadge();
        } catch {
        }
    },

    notify: async function (title, body, url) {
        if (!("Notification" in window))
            return false;
        if (Notification.permission === "default")
            await Notification.requestPermission();
        if (Notification.permission !== "granted")
            return false;

        const registration = await navigator.serviceWorker.getRegistration();
        const options = { body: body, icon: "icon-192.png", tag: "hoteldruid-desk", data: { url: url || "/messages" } };
        if (registration) {
            await registration.showNotification(title, options);
            return true;
        }

        new Notification(title, options);
        return true;
    }
};

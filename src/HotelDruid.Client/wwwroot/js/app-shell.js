window.hotelDruidApp = {
    downloadTextFile: function (fileName, contentType, text) {
        const blob = new Blob([text], { type: contentType || "text/html;charset=utf-8" });
        const url = URL.createObjectURL(blob);
        const link = document.createElement("a");
        link.href = url;
        link.download = fileName || "calendar.html";
        document.body.appendChild(link);
        link.click();
        link.remove();
        URL.revokeObjectURL(url);
    },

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

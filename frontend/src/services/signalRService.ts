import * as signalR from "@microsoft/signalr";

// أصل رابط الـ Hub هو أصل الـ API نفسه (services/api.ts): "/api" في الإنتاج لأن
// Nginx يحوّل /api و /hubs معاً إلى الباكند، ومضيف التطوير المباشر.
const HUB_ROOT = (() => {
  const base =
    import.meta.env.VITE_API_BASE_URL ||
    (import.meta.env.DEV ? "http://localhost:5000/api" : "/api");
  return base.replace(/\/api\/?$/, "");
})();

class SignalRService {
  private connection: signalR.HubConnection | null = null;

  public async startConnection(onNotificationReceived: (notification: any) => void) {
    if (this.connection && this.connection.state === signalR.HubConnectionState.Connected) {
      return;
    }

    const token = localStorage.getItem("token");
    if (!token) return;

    this.connection = new signalR.HubConnectionBuilder()
      .withUrl(`${HUB_ROOT}/hubs/notifications`, {
        accessTokenFactory: () => token,
      })
      .withAutomaticReconnect()
      .build();

    this.connection.on("ReceiveNotification", onNotificationReceived);

    try {
      await this.connection.start();
    } catch (err) {
      console.error("SignalR Connection Error: ", err);
    }
  }

  public async stopConnection() {
    if (this.connection) {
      this.connection.off("ReceiveNotification");
      await this.connection.stop();
      this.connection = null;
    }
  }
}

export const signalRService = new SignalRService();

# ============================================================
#  MeoW 推送服务 容器镜像
#  只用 aspnet 运行时（不装 SDK）：ipk 里带的是编译好的 dll，
#  路由上第一次启动只需拉一个运行时镜像，约 110MB，构建 10 秒内完成
# ============================================================
FROM mcr.microsoft.com/dotnet/aspnet:10.0

WORKDIR /app
COPY publish/ /app/

ENV ASPNETCORE_URLS=http://+:8091 \
    ASPNETCORE_ENVIRONMENT=Production \
    DOTNET_NOLOGO=1 \
    TZ=Asia/Shanghai

EXPOSE 8091
ENTRYPOINT ["dotnet", "MeowPushServer.dll"]

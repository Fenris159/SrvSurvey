# syntax=docker/dockerfile:1

FROM --platform=linux/amd64 mcr.microsoft.com/dotnet/sdk:10.0 AS restore
WORKDIR /source

COPY global.json Directory.Build.props SrvSurvey.slnx ./
COPY src/SrvSurvey.Core/SrvSurvey.Core.csproj src/SrvSurvey.Core/
COPY src/SrvSurvey.Desktop/SrvSurvey.Desktop.csproj src/SrvSurvey.Desktop/
COPY src/SrvSurvey.ReplayController/SrvSurvey.ReplayController.csproj src/SrvSurvey.ReplayController/
COPY src/ThirdParty/PipeWire.NET/PipeWire.NET.csproj src/ThirdParty/PipeWire.NET/
COPY tests/SrvSurvey.Core.Tests/SrvSurvey.Core.Tests.csproj tests/SrvSurvey.Core.Tests/
COPY tests/SrvSurvey.Desktop.Tests/SrvSurvey.Desktop.Tests.csproj tests/SrvSurvey.Desktop.Tests/
COPY tests/SrvSurvey.ReplayController.Tests/SrvSurvey.ReplayController.Tests.csproj tests/SrvSurvey.ReplayController.Tests/
COPY tools/SrvSurvey.LocalizationTool/SrvSurvey.LocalizationTool.csproj tools/SrvSurvey.LocalizationTool/

RUN dotnet restore SrvSurvey.slnx \
    && dotnet restore src/SrvSurvey.Desktop/SrvSurvey.Desktop.csproj --runtime linux-x64

FROM restore AS test
COPY src/ src/
COPY tests/ tests/
COPY tools/ tools/
RUN dotnet build SrvSurvey.slnx --configuration Release --no-restore \
    && dotnet test SrvSurvey.slnx --configuration Release --no-build --no-restore

FROM test AS native-openxr
RUN apt-get update \
    && apt-get install -y --no-install-recommends cmake g++ make \
    && rm -rf /var/lib/apt/lists/* \
    && cmake -S src/SrvSurvey.OpenXrLayer -B artifacts/openxr-build -DCMAKE_BUILD_TYPE=Release \
    && cmake --build artifacts/openxr-build --parallel \
    && ctest --test-dir artifacts/openxr-build --output-on-failure \
    && cmake --install artifacts/openxr-build --prefix artifacts/openxr-linux

FROM native-openxr AS publish
RUN dotnet publish src/SrvSurvey.Desktop/SrvSurvey.Desktop.csproj \
    --configuration Release \
    --runtime linux-x64 \
    --self-contained true \
    --no-restore \
    --output /artifacts/linux-x64 \
    -p:DebugType=None \
    -p:DebugSymbols=false

# Export the publish directory with:
# docker build --output type=local,dest=./artifacts/docker .
FROM scratch AS export
USER 65532:65532
COPY --from=publish /artifacts/linux-x64/ /

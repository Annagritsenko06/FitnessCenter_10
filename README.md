docker compose up --build -d
docker compose ps
docker compose logs -f server
docker compose logs db
docker compose logs server
docker compose stop server
docker compose ps
docker compose start server
docker compose logs --since 2m server

$env:FITNESSCENTER_RUN_DOCKER_TESTS = "1"
dotnet test FitnessServiceTest\FitnessServiceTest.csproj --filter "Category=Docker"
Remove-Item Env:FITNESSCENTER_RUN_DOCKER_TESTS

## Lab 10: Jenkins CI/CD

The root `Jenkinsfile` defines Checkout, Restore, Build, Test, Package, and
Deploy stages. Configure a Jenkins Pipeline job to load this file from the
project's Git repository (Pipeline script from SCM).

The Jenkins agent needs .NET 10 SDK, Git, Docker with Compose, `kubectl`, and
access to the Kubernetes context used for the `fitnesscenter-server` Deployment.
This Jenkinsfile uses Windows `bat` steps, so configure the job to run on a
Windows Jenkins agent.
The Test stage starts an isolated, build-specific Compose database and API
because the existing API tests call `http://127.0.0.1:5000`, runs the regular
test suite and the Docker-gated tests, then removes the test containers and
volume. A failed test stops the Pipeline before Package and Deploy.

Each successful build creates `fitnesscenter_9-server:<BUILD_NUMBER>` and
updates container `server` in Deployment `fitnesscenter-server`. Enable the
`LOAD_IMAGE_TO_MINIKUBE` build parameter when the cluster is Minikube and does
not share the Jenkins Docker Engine. For Docker Desktop Kubernetes, leave it
disabled when both use the same local image store.

After creating a Git repository and pushing the project, configure Jenkins
credentials if the repository is private, then run the Pipeline. For manual
verification, check `kubectl rollout status deployment/fitnesscenter-server`,
`kubectl get pods`, and `kubectl describe deployment fitnesscenter-server`.
To test the app through its Service, run
`kubectl port-forward service/fitnesscenter-server 8080:8080`, open
`http://localhost:8080/swagger`, and try three operations such as client
registration, membership purchase, and training booking. Do not commit access
tokens, passwords, or kubeconfig data to the repository.

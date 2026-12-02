pipeline {
    agent any

    options {
        disableConcurrentBuilds()
        skipDefaultCheckout()
    }

    parameters {
        booleanParam(
            name: 'LOAD_IMAGE_TO_MINIKUBE',
            defaultValue: false,
            description: 'Включите, если Kubernetes работает в Minikube и не видит образы Docker Engine Jenkins.'
        )
    }

    environment {
        SOLUTION_FILE = 'FitnessCenter.slnx'
        TEST_PROJECT = 'FitnessServiceTest/FitnessServiceTest.csproj'
        IMAGE_NAME = 'fitnesscenter_9-server'
        K8S_DEPLOYMENT = 'fitnesscenter-server'
        K8S_CONTAINER = 'server'
        COMPOSE_PROJECT_NAME = "fitnesscenter-ci-${BUILD_NUMBER}"
    }

    stages {
        stage('Checkout') {
            steps {
                checkout scm
            }
        }

        stage('Restore') {
            steps {
                bat 'dotnet restore %SOLUTION_FILE%'
            }
        }

        stage('Build') {
            steps {
                bat 'dotnet build %SOLUTION_FILE% --configuration Release --no-restore'
            }
        }

        stage('Test') {
            steps {
                withCredentials([string(
                    credentialsId: 'fitnesscenter-test-db-password',
                    variable: 'POSTGRES_PASSWORD'
                )]) {
                    bat '''
                        @echo off
                        set "FITNESSCENTER_RUN_DOCKER_TESTS="
                        docker compose up --build --detach
                        if errorlevel 1 exit /b %errorlevel%

                        powershell -NoProfile -Command "$deadline = (Get-Date).AddSeconds(120); do { try { $response = Invoke-WebRequest -UseBasicParsing -Uri 'http://127.0.0.1:5000/api/trainers' -TimeoutSec 5; if ($response.StatusCode -eq 200) { exit 0 } } catch { Start-Sleep -Seconds 2 } } while ((Get-Date) -lt $deadline); exit 1"
                        if errorlevel 1 goto server_not_ready

                        dotnet test %TEST_PROJECT% --configuration Release --no-build --logger "console;verbosity=normal"
                        if errorlevel 1 exit /b %errorlevel%

                        set "FITNESSCENTER_RUN_DOCKER_TESTS=1"
                        dotnet test %TEST_PROJECT% --configuration Release --no-build --filter "Category=Docker" --logger "console;verbosity=normal"
                        set "DOCKER_TEST_EXIT=%errorlevel%"
                        set "FITNESSCENTER_RUN_DOCKER_TESTS="
                        if not "%DOCKER_TEST_EXIT%"=="0" exit /b %DOCKER_TEST_EXIT%
                        exit /b 0

                        :server_not_ready
                        docker compose logs server
                        echo Тестовый сервер не стал доступен на http://127.0.0.1:5000.
                        exit /b 1
                    '''
                }
            }
            post {
                always {
                    bat 'docker compose down --volumes --remove-orphans'
                }
            }
        }

        stage('Package') {
            steps {
                script {
                    def image = "${env.IMAGE_NAME}:${env.BUILD_NUMBER}"
                    bat "docker build --file FitnessCenter.Server2/Dockerfile --tag ${image} ."
                }
            }
        }

        stage('Deploy') {
            steps {
                script {
                    def image = "${env.IMAGE_NAME}:${env.BUILD_NUMBER}"
                    if (params.LOAD_IMAGE_TO_MINIKUBE) {
                        bat "minikube image load ${image}"
                    }

                    bat """
                        kubectl set image deployment/${env.K8S_DEPLOYMENT} ${env.K8S_CONTAINER}=${image}
                        if errorlevel 1 exit /b %errorlevel%
                        kubectl rollout status deployment/${env.K8S_DEPLOYMENT} --timeout=180s
                        if errorlevel 1 exit /b %errorlevel%
                        kubectl get deployment/${env.K8S_DEPLOYMENT} -o wide
                        kubectl get pods -l app=fitnesscenter-server -o wide
                    """
                }
            }
        }
    }
}
